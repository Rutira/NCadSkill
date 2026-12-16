using System;
using System.Collections.Generic;
using System.Text;
using HostMgd.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using Teigha.Runtime; // CommandMethod (nanoCAD SDK)
using Application = HostMgd.ApplicationServices.Application; // разрешение конфликтов

namespace NCadSkill.Commands
{
    /// <summary>
    /// Шаг 6 роадмапа pdf-recognition-plan: ЯДРО РАСПОЗНАВАНИЯ ОСТАЛЬНЫХ
    /// ТИПОВ ОБЪЕКТОВ — размеры/выноски/штриховки/таблицы импортированного
    /// PDF (Dimension/Leader/Hatch/Table в *Model_Space) -> объекты NanoCad
    /// на стандартных слоях NCS_РАЗМЕРЫ/NCS_Выноски/NCS_Таблицы (+NCS_Штриховки)
    /// с удалением исходных примитивов (паттерн ядра шага 5
    /// RecognizeTextCore: создание + удаление исходных примитивов).
    /// Отличия от шага 5 (копия по свойствам):
    /// - механизм клонирования — Database.DeepCloneObjects ( deep clone с
    ///   IdMapping): единый для всех типов, сохраняет геометрию/оформление
    ///   Dimension-подклассов, Table-ячеек, Hatch-контуры (копия по свойствам
    ///   для этих типов затруднительна/невозможна);
    /// - цепочка предобработки дополнена PEDIT (ПОЛРЕД) + BOUNDARY (КОНТУР)
    ///   (дополнение видения сессии 7: «замкните контуры деталей») — опции
    ///   потока распознавания, очередь через SendStringToExecute; постановка
    ///   в очередь вынесена на уровень команды (QueuePreprocessing) — единая
    ///   точка для всего потока распознавания (надписи + остальные типы);
    /// - окно выбора задаётся ОДИН раз на уровне команды (пресет через
    ///   Options.UsePresetWindow) — без повторных приглашений углов.
    /// Enterprise-слои P&ID (agents/pid-enterprise-layers.md): ядро создаёт
    /// только NCS_*-слои и переносит распознанные объекты на них; слои
    /// предприятия (Трубы/Клапаны/Продукт/...) не изменяются (NCS_* не
    /// конфликтует с enterprise-набором — отчёт §5).
    /// </summary>
    public static class RecognizeObjectsCore
    {
        /// <summary>Имя автономной команды ядра распознавания остальных типов.</summary>
        public const string CommandName = "NCS_PDF_RECOGNIZE_OBJECTS";

        /// <summary>
        /// Стандартный слой штриховок — ДОПОЛНЕНИЕ к списку слоёв видения
        /// (NCS_РАЗМЕРЫ/NCS_Выноски/NCS_Таблицы/NCS_Надписи): видение требует
        /// преобразовать и штриховки («создать объекты и удалить исходные
        /// примитивы»), а целевой слой для них в списке не задан — создан
        /// NCS_Штриховки по той же схеме «создавать при отсутствии»
        /// (решение зафиксировано в итогах шага 6; подтверждение владельца —
        /// открытый пункт плана).
        /// </summary>
        public const string LayerHatches = "NCS_Штриховки";

        /// <summary>Полный набор стандартных слоёв NCS_* (создаются при отсутствии).</summary>
        private static readonly string[] StandardLayers =
        {
            RecognizeTextCore.LayerTexts,      // NCS_Надписи (шаг 5)
            RecognizeTextCore.LayerDims,       // NCS_РАЗМЕРЫ
            RecognizeTextCore.LayerLeaders,    // NCS_Выноски
            RecognizeTextCore.LayerTables,     // NCS_Таблицы
            LayerHatches                       // NCS_Штриховки (шаг 6)
        };

        /// <summary>Настройки потока распознавания остальных типов (собираются формой шага 4).</summary>
        public class Options
        {
            /// <summary>Область = окно выбора (пресет задаёт команда один раз на поток).</summary>
            public bool WindowArea;

            /// <summary>Окно задано извне (пресет команды — без повторного приглашения углов).</summary>
            public bool UsePresetWindow;
            public double PresetMinX;
            public double PresetMinY;
            public double PresetMaxX;
            public double PresetMaxY;

            /// <summary>Предобработка: ОЧИСТИТЬ (PURGE) — ставится в очередь QueuePreprocessing.</summary>
            public bool Purge;

            /// <summary>Предобработка: ПОВТОР (OVERKILL).</summary>
            public bool Overkill;

            /// <summary>Предобработка: ПОЛРЕД (PEDIT) — замыкание контуров (дополнение сессии 7).</summary>
            public bool Pedit;

            /// <summary>Предобработка: КОНТУР (BOUNDARY) — замыкание контуров (дополнение сессии 7).</summary>
            public bool Boundary;

            /// <summary>Распознавать размеры (Dimension).</summary>
            public bool Dims = true;

            /// <summary>Распознавать выноски (Leader).</summary>
            public bool Leaders = true;

            /// <summary>Распознавать штриховки (Hatch).</summary>
            public bool Hatches = true;

            /// <summary>Распознавать таблицы (Table).</summary>
            public bool Tables = true;
        }

        /// <summary>Результат работы ядра (журналируется командой).</summary>
        public class Report
        {
            public int DimsCreated;
            public int DimsErased;
            public int DimsSkipped;
            public int LeadersCreated;
            public int LeadersErased;
            public int LeadersSkipped;
            public int HatchesCreated;
            public int HatchesErased;
            public int HatchesSkipped;
            public int TablesCreated;
            public int TablesErased;
            public int TablesSkipped;
            public int LayersCreated;
            public int LayersExisted;
            public bool WindowAborted;
            public readonly List<string> Lines = new List<string>();

            public void Add(string line)
            {
                Lines.Add(line);
            }
        }

        /// <summary>
        /// Постановка предобработки в очередь потока распознавания (единая точка
        /// для всего потока: вызывается командой ДО ядер распознавания). Порядок
        /// цепочки — по дополнению видения сессии 7: PURGE (ОЧИСТИТЬ) ->
        /// OVERKILL (ПОВТОР) -> PEDIT (ПОЛРЕД) -> BOUNDARY (КОНТУР). Встроенные
        /// команды выполняются после завершения текущей команды (очередь
        /// SendStringToExecute — скилл §8); PEDIT/BOUNDARY интерактивны
        /// (промпты командной строки — как PURGE/OVERKILL на шаге 5).
        /// </summary>
        public static void QueuePreprocessing(Document doc, Options opt, Report rep)
        {
            if (doc == null)
            {
                return;
            }
            if (opt.Purge)
            {
                TryQueueCommand(doc, "PURGE", rep, "ОЧИСТИТЬ");
            }
            if (opt.Overkill)
            {
                TryQueueCommand(doc, "OVERKILL", rep, "ПОВТОР");
            }
            if (opt.Pedit)
            {
                TryQueueCommand(doc, "PEDIT", rep, "ПОЛРЕД");
            }
            if (opt.Boundary)
            {
                TryQueueCommand(doc, "BOUNDARY", rep, "КОНТУР");
            }
        }

        /// <summary>
        /// Выполняет распознавание размеров/выносок/штриховок/таблиц текущего
        /// чертежа (модифицирует *Model_Space: deep clone объектов на NCS_*-слои
        /// + удаление исходных примитивов; транзакция — откат при исключении).
        /// </summary>
        public static Report RunObjectRecognition(Document doc, Options opt)
        {
            var rep = new Report();
            if (doc == null)
            {
                rep.Add(CommandName + ": нет активного документа");
                return rep;
            }
            var db = doc.Database;
            if (db == null)
            {
                rep.Add(CommandName + ": нет базы данных чертежа");
                return rep;
            }

            // 1. Область: пресет команды (окно задаётся один раз на весь поток
            // распознавания) либо собственное приглашение углов (прямые вызовы API).
            double minX = double.MinValue, minY = double.MinValue;
            double maxX = double.MaxValue, maxY = double.MaxValue;
            bool hasWindow = false;
            if (opt.WindowArea)
            {
                if (opt.UsePresetWindow)
                {
                    minX = opt.PresetMinX;
                    minY = opt.PresetMinY;
                    maxX = opt.PresetMaxX;
                    maxY = opt.PresetMaxY;
                    hasWindow = true;
                    rep.Add(CommandName + ": область = заданное окно [" + minX + "," + minY + ".." + maxX + "," + maxY + "]");
                }
                else
                {
                    // Паттерн шага 5: два угла Editor.GetCorner (ESC = отмена).
                    string msg1 = "NCS: угол 1 области распознавания (ESC - отмена распознавания)";
                    string msg2 = "NCS: угол 2 области распознавания";
                    var r1 = doc.Editor.GetCorner(msg1, Point3d.Origin);
                    if (r1.Status.ToString() != "OK")
                    {
                        rep.WindowAborted = true;
                        rep.Add(CommandName + ": окно выбора — угол 1 не задан (ESC) — распознавание отменено, примитивы не изменялись");
                        return rep;
                    }
                    var r2 = doc.Editor.GetCorner(msg2, r1.Value);
                    if (r2.Status.ToString() != "OK")
                    {
                        rep.WindowAborted = true;
                        rep.Add(CommandName + ": окно выбора — угол 2 не задан (ESC) — распознавание отменено, примитивы не изменялись");
                        return rep;
                    }
                    minX = Math.Min(r1.Value.X, r2.Value.X);
                    maxX = Math.Max(r1.Value.X, r2.Value.X);
                    minY = Math.Min(r1.Value.Y, r2.Value.Y);
                    maxY = Math.Max(r1.Value.Y, r2.Value.Y);
                    hasWindow = true;
                    rep.Add(CommandName + ": область = окно выбора [" + minX + "," + minY + ".." + maxX + "," + maxY + "]");
                }
            }

            // 2. Транзакция: слои + скан + deep clone + перенос на слой + удаление исходных.
            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    EnsureStandardLayers(db, tr, rep);

                    var blockTable = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                    if (blockTable == null)
                    {
                        rep.Add(CommandName + ": нет таблицы блоков — распознавание пропущено");
                        tr.Commit();
                        return rep;
                    }

                    ObjectId modelSpaceId = ObjectId.Null;
                    BlockTableRecord? modelBtr = null;
                    foreach (ObjectId btId in blockTable)
                    {
                        // ForWrite: Erase/добавление клонов в *Model_Space требуют записи
                        // (урок сессии 9: ForRead -> eNotOpenForWrite + откат транзакции).
                        var btr = tr.GetObject(btId, OpenMode.ForWrite) as BlockTableRecord;
                        if (btr == null || btr.Name != "*Model_Space")
                        {
                            continue;
                        }
                        modelSpaceId = btId;
                        modelBtr = btr;
                        break;
                    }
                    if (modelBtr == null)
                    {
                        rep.Add(CommandName + ": нет *Model_Space — распознавание пропущено");
                        tr.Commit();
                        return rep;
                    }

                    var layerTable = tr.GetObject(db.LayerTableId, OpenMode.ForRead) as LayerTable;

                    // 2a. Скан: сбор ObjectId источников по типам (окно = пересечение
                    // габаритов с окном; пропуск уже распознанных — на целевом слое).
                    var dimSrc = new List<ObjectId>();
                    var leaderSrc = new List<ObjectId>();
                    var hatchSrc = new List<ObjectId>();
                    var tableSrc = new List<ObjectId>();
                    int scanned = 0;
                    foreach (ObjectId entId in modelBtr)
                    {
                        var ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                        if (ent == null)
                        {
                            continue;
                        }
                        scanned++;

                        string? kind = null;
                        if (opt.Dims && ent is Dimension) kind = "dim";
                        else if (opt.Leaders && ent is Leader) kind = "leader";
                        else if (opt.Hatches && ent is Hatch) kind = "hatch";
                        else if (opt.Tables && ent is Table) kind = "table";
                        if (kind == null)
                        {
                            continue;
                        }

                        // Окно выбора: пересечение габаритов с окном (GeometricExtents
                        // может бросить на пустых объектах — при неизвестных габаритах
                        // объект ВКЛЮЧАется, чтобы не терять распознавание).
                        if (hasWindow)
                        {
                            bool inWindow = true;
                            try
                            {
                                var ext = ent.GeometricExtents; // Extents3d: MinPoint/MaxPoint
                                inWindow = ext.MinPoint.X <= maxX && ext.MaxPoint.X >= minX &&
                                           ext.MinPoint.Y <= maxY && ext.MaxPoint.Y >= minY;
                            }
                            catch { /* габариты недоступны — включать */ }
                            if (!inWindow)
                            {
                                continue;
                            }
                        }

                        // Целевой слой типа; пропуск, если объект уже на нём (распознан ранее).
                        ObjectId targetLayerId = ObjectId.Null;
                        if (layerTable != null)
                        {
                            string layerName =
                                kind == "dim" ? RecognizeTextCore.LayerDims :
                                kind == "leader" ? RecognizeTextCore.LayerLeaders :
                                kind == "hatch" ? LayerHatches :
                                RecognizeTextCore.LayerTables;
                            targetLayerId = FindLayer(layerTable, tr, layerName);
                            if (!targetLayerId.IsNull && ent.LayerId == targetLayerId)
                            {
                                // уже на целевом слое — пропуск (счётчик пропусков)
                                if (kind == "dim") rep.DimsSkipped++;
                                else if (kind == "leader") rep.LeadersSkipped++;
                                else if (kind == "hatch") rep.HatchesSkipped++;
                                else rep.TablesSkipped++;
                                continue;
                            }
                        }

                        if (kind == "dim") dimSrc.Add(entId);
                        else if (kind == "leader") leaderSrc.Add(entId);
                        else if (kind == "hatch") hatchSrc.Add(entId);
                        else tableSrc.Add(entId);
                    }
                    rep.Add(CommandName + ": скан *Model_Space: примитивов=" + scanned +
                        "; кандидатов: размеры=" + dimSrc.Count + ", выноски=" + leaderSrc.Count +
                        ", штриховки=" + hatchSrc.Count + ", таблицы=" + tableSrc.Count);

                    // 2b. Deep clone по типам (отдельный вызов на тип — изоляция
                    // ошибок; клоны добавляются во *Model_Space, затем переносятся
                    // на целевой слой; исходные примитивы удаляются).
                    if (dimSrc.Count > 0)
                        CloneAndMove(db, tr, modelSpaceId, dimSrc, RecognizeTextCore.LayerDims, rep, "dims",
                            ref rep.DimsCreated, ref rep.DimsErased);
                    if (leaderSrc.Count > 0)
                        CloneAndMove(db, tr, modelSpaceId, leaderSrc, RecognizeTextCore.LayerLeaders, rep, "leaders",
                            ref rep.LeadersCreated, ref rep.LeadersErased);
                    if (hatchSrc.Count > 0)
                        CloneAndMove(db, tr, modelSpaceId, hatchSrc, LayerHatches, rep, "hatches",
                            ref rep.HatchesCreated, ref rep.HatchesErased);
                    if (tableSrc.Count > 0)
                        CloneAndMove(db, tr, modelSpaceId, tableSrc, RecognizeTextCore.LayerTables, rep, "tables",
                            ref rep.TablesCreated, ref rep.TablesErased);

                    tr.Commit();
                }
            }
            catch (System.Exception ex) // полное имя: Teigha.Runtime.Exception конфликтует
            {
                rep.Add(CommandName + ": ОШИБКА транзакции: " + ex.Message);
                Diagnostics.Write(CommandName + ": ОШИБКА: " + ex.Message);
            }

            return rep;
        }

        /// <summary>
        /// Клонирование списка источников во *Model_Space (Database.DeepCloneObjects +
        /// IdMapping), перенос клонов на целевой слой и удаление исходных примитивов.
        /// Ошибка одного типа не прерывает остальные (изолированный try/catch).
        /// </summary>
        private static void CloneAndMove(Database db, Transaction tr, ObjectId modelSpaceId,
            List<ObjectId> srcIds, string targetLayerName, Report rep, string humanType,
            ref int created, ref int erased)
        {
            try
            {
                ObjectId targetLayerId = ObjectId.Null;
                var layerTable = tr.GetObject(db.LayerTableId, OpenMode.ForRead) as LayerTable;
                if (layerTable != null)
                {
                    targetLayerId = FindLayer(layerTable, tr, targetLayerName);
                }
                if (targetLayerId.IsNull)
                {
                    rep.Add(CommandName + ": слой " + targetLayerName + " недоступен — " + humanType + " пропущены");
                    return;
                }

                var ids = new ObjectIdCollection();
                foreach (ObjectId id in srcIds)
                {
                    ids.Add(id);
                }

                // Deep clone с картой Id (фактическая сигнатура ПО ЗНАЧению:
                // ObjectIdCollection, ObjectId owner, IdMapping, bool deferTranslation —
                // «ref» в доках ncNET_ref (C#- и VB-синтаксис) = артефакт декомпиляции,
                // подтверждено CS1615 при ref — тот же паттерн, что SendStringToExecute
                // (сессия 8) и GetDictionaryKey (сессия 7), скилл §8).
                var idMap = new IdMapping();
                db.DeepCloneObjects(ids, modelSpaceId, idMap, false);

                // Перенос клонов на целевой слой + удаление исходных примитивов.
                foreach (ObjectId srcId in srcIds)
                {
                    // IdPair из Lookup: Value = ObjectId клона (Null, если клона нет;
                    // Lookup может бросить на отсутствующем ключе — try/catch).
                    // Сравнение с null не используется (CS8073: тип IdPair — значение).
                    ObjectId cloneId = ObjectId.Null;
                    try
                    {
                        var pair = idMap.Lookup(srcId);
                        cloneId = pair.Value;
                    }
                    catch { /* Lookup может бросить на отсутствующем ключе */ }

                    if (cloneId.IsNull)
                    {
                        rep.Add(CommandName + ": " + humanType + ": не найден клон для исходного " + srcId.Handle + " — пропуск переноса");
                        continue;
                    }
                    var clone = tr.GetObject(cloneId, OpenMode.ForWrite) as Entity;
                    if (clone == null)
                    {
                        rep.Add(CommandName + ": " + humanType + ": клон " + cloneId.Handle + " — не Entity, пропуск");
                        continue;
                    }
                    clone.LayerId = targetLayerId;
                    created++;

                    // Удаление исходного примитива (паттерн шага 5: UpgradeOpen + Erase).
                    var src = tr.GetObject(srcId, OpenMode.ForRead) as Entity;
                    if (src != null)
                    {
                        src.UpgradeOpen();
                        src.Erase();
                        erased++;
                    }
                }
                rep.Add(CommandName + ": " + humanType + ": клонировано=" + created + ", удалено исходных=" + erased +
                    ", слой=" + targetLayerName);
            }
            catch (System.Exception ex)
            {
                rep.Add(CommandName + ": ОШИБКА " + humanType + ": " + ex.Message);
                Diagnostics.Write(CommandName + ": ОШИБКА " + humanType + ": " + ex.Message);
            }
        }

        /// <summary>Постановка встроенной команды в очередь (SendStringToExecute).</summary>
        private static void TryQueueCommand(Document doc, string cmd, Report rep, string humanName)
        {
            try
            {
                doc.SendStringToExecute(cmd, false, false, true);
                rep.Add(CommandName + ": предобработка/источник запрошен: " + humanName + " (" + cmd + ")");
            }
            catch (System.Exception ex)
            {
                rep.Add(CommandName + ": ОШИБКА вызова " + cmd + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Создание стандартных слоёв NCS_* при отсутствии (видение пользователя:
        /// «использовать (создавать при отсутствии стандартные слои...)» +
        /// NCS_Штриховки шага 6). Существующие — счёт «уже существует».
        /// </summary>
        private static void EnsureStandardLayers(Database db, Transaction tr, Report rep)
        {
            var lt = tr.GetObject(db.LayerTableId, OpenMode.ForWrite) as LayerTable;
            if (lt == null)
            {
                rep.Add(CommandName + ": нет таблицы слоёв");
                return;
            }
            foreach (string name in StandardLayers)
            {
                if (HasLayer(lt, tr, name))
                {
                    rep.LayersExisted++;
                    continue;
                }
                var rec = new LayerTableRecord { Name = name };
                lt.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
                rep.LayersCreated++;
                rep.Add(CommandName + ": создан стандартный слой: " + name);
            }
        }

        /// <summary>Поиск слоя по имени (регистронезависимо); Null если нет.</summary>
        private static ObjectId FindLayer(LayerTable lt, Transaction tr, string name)
        {
            foreach (ObjectId id in lt)
            {
                var rec = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                if (rec != null && string.Equals(rec.Name, name, StringComparison.OrdinalIgnoreCase))
                    return id;
            }
            return ObjectId.Null;
        }

        /// <summary>Поиск слоя по имени (регистронезависимо).</summary>
        private static bool HasLayer(LayerTable lt, Transaction tr, string name)
        {
            foreach (ObjectId id in lt)
            {
                var rec = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                if (rec != null && string.Equals(rec.Name, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}