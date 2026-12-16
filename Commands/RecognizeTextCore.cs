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
    /// Шаг 5 роадмапа pdf-recognition-plan: ЯДРО РАСПОЗНАВАНИЯ ТЕКСТОВЫХ
    /// НАДПИСЕЙ — текстовые объекты импортированного PDF (DBText/MText в
    /// *Model_Space) -> объекты NanoCad на стандартном слое NCS_Надписи
    /// (создание + удаление исходных примитивов — видение пользователя),
    /// плюс:
    /// - стандартные слои NCS_Надписи/NCS_РАЗМЕРЫ/NCS_Выноски/NCS_Таблицы
    ///   (создаются при отсутствии — видение «использовать (создавать при
    ///   отсутствии стандартные слои...)»);
    /// - цепочка предобработки PURGE (ОЧИСТИТЬ) + OVERKILL (ПОВТОР) как ОПЦИИ
    ///   потока распознавания — вызовы встроенных команд через
    ///   SendStringToExecute (дополнение видения сессии 7; PEDIT/BOUNDARY —
    ///   шаг 6 роадмапа);
    /// - источник распознавания SHX («Импорт» -&gt; «Распознать текст SHX»,
    ///   дополнение сессии 7): имя команды — открытый пункт №5 плана
    ///   (PdfRecognizeCommands.ShxRecognizeCommandName, пусто = «уточняется»);
    /// - область «окно выбора»: два угла через Editor.GetCorner (плейсхолдер
    ///   шага 4 реализован на этом шаге);
    /// - статистика тексто-подобной геометрии (мелкие полилинии/сплайны/дуги —
    ///   кандидаты «распознанного» текста из PDF; распознавание содержимого
    ///   требует SHX/OCR-источника — открытый пункт №5): счётчик примитивов и
    ///   зон сетки 10x10 (только отчёт, примитивы не изменяются).
    /// Типы остальных объектов (размеры/выноски/штриховки/таблицы) — шаг 6.
    /// </summary>
    public static class RecognizeTextCore
    {
        /// <summary>Имя автономной команды ядра распознавания надписей.</summary>
        public const string CommandName = "NCS_PDF_RECOGNIZE_TEXT";

        /// <summary>Стандартный слой текстовых надписей (видение пользователя).</summary>
        public const string LayerTexts = "NCS_Надписи";

        /// <summary>Стандартные слои остальных типов (создаются при отсутствии).</summary>
        public const string LayerDims = "NCS_РАЗМЕРЫ";
        public const string LayerLeaders = "NCS_Выноски";
        public const string LayerTables = "NCS_Таблицы";

        /// <summary>Порог «тексто-подобной» геометрии: габарит примитива &lt; порога (ед. чертежа).</summary>
        private const double TextLikeMaxDim = 5.0;

        /// <summary>Шаг сетки зон тексто-подобной геометрии (ед. чертежа).</summary>
        private const double ZoneGrid = 10.0;

        /// <summary>Настройки потока распознавания (собираются формой шага 4).</summary>
        public class Options
        {
            /// <summary>Область = окно выбора (два угла в командной строке).</summary>
            public bool WindowArea;

            /// <summary>Окно задано извне (пресет команды — шаг 6: угры запрашиваются
            /// ОДИН раз на уровне команды для всего потока распознавания; без
            /// повторных приглашений при запуске нескольких ядер).</summary>
            public bool UsePresetWindow;
            public double PresetMinX;
            public double PresetMinY;
            public double PresetMaxX;
            public double PresetMaxY;

            /// <summary>Предобработка: ОЧИСТИТЬ (PURGE) перед распознаванием.</summary>
            public bool Purge;

            /// <summary>Предобработка: ПОВТОР (OVERKILL) перед распознаванием.</summary>
            public bool Overkill;

            /// <summary>Использовать встроенный источник «Распознать текст SHX».</summary>
            public bool ShxSource;
        }

        /// <summary>Результат работы ядра (журналируется командой).</summary>
        public class Report
        {
            public int TextsCreated;
            public int TextsErased;
            public int TextsSkippedOnLayer;
            public int LayersCreated;
            public int LayersExisted;
            public int TextLikePrimitives;
            public int TextLikeZones;
            public bool WindowAborted;
            public readonly List<string> Lines = new List<string>();

            public void Add(string line)
            {
                Lines.Add(line);
            }
        }

        /// <summary>
        /// Выполняет распознавание текстовых надписей текущего чертежа
        /// (модифицирует *Model_Space: создание объектов на NCS_Надписи +
        /// удаление исходных примитивов; транзакция — откат при исключении).
        /// </summary>
        public static Report RunTextRecognition(Document doc, Options opt)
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

            // 1. Предобработка (опции потока; дополнение видения сессии 7):
            // встроенные команды ставятся в очередь после завершения текущей
            // команды (паттерн SendStringToExecute — скилл §8, урок сессии 8).
            if (opt.Purge)
            {
                TryQueueCommand(doc, "PURGE", rep, "ОЧИСТИТЬ");
            }
            if (opt.Overkill)
            {
                TryQueueCommand(doc, "OVERKILL", rep, "ПОВТОР");
            }

            // 2. Источник SHX («Распознать текст SHX» — открытый пункт №5).
            if (opt.ShxSource)
            {
                string shxCmd = PdfRecognizeCommands.ShxRecognizeCommandName;
                if (!string.IsNullOrEmpty(shxCmd))
                {
                    TryQueueCommand(doc, shxCmd, rep, "SHX-распознавание");
                }
                else
                {
                    rep.Add(CommandName + ": SHX-источник выбран, но имя команды не определено (открытый пункт №5) — ветка SHX пропущена");
                }
            }

            // 3. Область «окно выбора»: два угла (плейсхолдер шага 4 -> шаг 5).
            double minX = double.MinValue, minY = double.MinValue;
            double maxX = double.MaxValue, maxY = double.MaxValue;
            bool hasWindow = false;
            if (opt.WindowArea && opt.UsePresetWindow)
            {
                // Шаг 6: окно задано пресетом на уровне команды (единый поток
                // распознавания надписей + остальных типов — без повторных
                // приглашений углов).
                minX = opt.PresetMinX;
                minY = opt.PresetMinY;
                maxX = opt.PresetMaxX;
                maxY = opt.PresetMaxY;
                hasWindow = true;
                rep.Add(CommandName + ": область = заданное окно [" + minX + "," + minY + ".." + maxX + "," + maxY + "]");
            }
            if (opt.WindowArea && !opt.UsePresetWindow)
            {
                // GetCorner: сигнатура по докам ncNET_ref — (ref string, Point3d) ->
                // PromptPointResult; «ref» у строки — как в VB-доках (артефакт
                // декомпиляции или реально — проверено сборкой; при CS1615
                // раскомментировать ref ниже).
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

            // 4. Транзакция: слои + распознавание надписей + статистика геометрии.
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

                    ObjectId textLayerId = ObjectId.Null;
                    foreach (ObjectId btId in blockTable)
                    {
                        // ForWrite: AppendEntity/Erase в *Model_Space требуют записи
                        // (урок сессии 9: ForRead -> eNotOpenForWrite, транзакция откат).
                        var btr = tr.GetObject(btId, OpenMode.ForWrite) as BlockTableRecord;
                        if (btr == null || btr.Name != "*Model_Space") continue;

                        // Слой назначения: создан/найден на шаге 4.
                        var lt = tr.GetObject(db.LayerTableId, OpenMode.ForRead) as LayerTable;
                        if (lt != null)
                            textLayerId = FindLayer(lt, tr, textLayerNameKey);

                        var zones = new HashSet<string>();
                        foreach (ObjectId entId in btr)
                        {
                            var ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                            if (ent == null) continue;

                            bool isText = ent is DBText || ent is MText;
                            if (isText)
                            {
                                if (hasWindow && !PositionInWindow(ent, minX, minY, maxX, maxY))
                                    continue;
                                if (textLayerId.IsNull)
                                {
                                    rep.Add(CommandName + ": слой NCS_Надписи недоступен — надписи пропущены");
                                    continue;
                                }
                                if (ent.LayerId == textLayerId)
                                {
                                    rep.TextsSkippedOnLayer++; // уже распознано
                                    continue;
                                }
                                // Создание распознанного объекта + удаление исходного примитива.
                                // Копирование по свойствам (нулевого DeepClone в SDK 25 НЕТ:
                                // доступен только 3-аргументный DBObject.DeepClone -> DBObject —
                                // подтверждено сборкой CS7036/CS1061).
                                Entity? clone = CloneTextEntity(ent);
                                if (clone == null)
                                {
                                    rep.Add(CommandName + ": неизвестный тип надписи пропущен");
                                    continue;
                                }
                                clone.LayerId = textLayerId;
                                btr.AppendEntity(clone);
                                tr.AddNewlyCreatedDBObject(clone, true);
                                ent.UpgradeOpen();
                                ent.Erase();
                                rep.TextsCreated++;
                                rep.TextsErased++;
                                continue;
                            }

                            // Статистика тексто-подобной геометрии (отчёт).
                            // (DBPolyline в SDK 25 НЕТ — подтверждено CS0246; лёгкая полилиния = Polyline.)
                            if (ent is Polyline || ent is Spline ||
                                ent is Arc || ent is Circle || ent is Ellipse)
                            {
                                try
                                {
                                    var ext = ent.GeometricExtents; // Extents3d: MinPoint/MaxPoint
                                    double w = ext.MaxPoint.X - ext.MinPoint.X;
                                    double h = ext.MaxPoint.Y - ext.MinPoint.Y;
                                    double maxDim = Math.Max(w, h);
                                    if (maxDim < TextLikeMaxDim)
                                    {
                                        rep.TextLikePrimitives++;
                                        zones.Add(((int)Math.Floor(ext.MinPoint.X / ZoneGrid)) + ":" +
                                                  ((int)Math.Floor(ext.MinPoint.Y / ZoneGrid)));
                                    }
                                }
                                catch { /* GeometricExtents может бросить — пропуск */ }
                            }
                        }
                        rep.TextLikeZones = zones.Count;
                        break;
                    }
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

        // Ключ слоя для Has/Index таблицы слоёв (регистронезависимо — как в CAD).
        private const string textLayerNameKey = LayerTexts;

        /// <summary>
        /// Копия текстового объекта (DBText/MText) по свойствам — исходник
        /// не изменяется; слой назначения задаёт вызывающий код.
        /// </summary>
        private static Entity? CloneTextEntity(Entity ent)
        {
            if (ent is DBText srcT)
            {
                return new DBText
                {
                    TextString = srcT.TextString,
                    Height = srcT.Height,
                    Position = srcT.Position,
                    Rotation = srcT.Rotation,
                    WidthFactor = srcT.WidthFactor,
                    Oblique = srcT.Oblique,
                    Color = srcT.Color
                };
            }
            if (ent is MText srcM)
            {
                return new MText
                {
                    Contents = srcM.Contents,
                    Height = srcM.Height,
                    Location = srcM.Location,
                    Width = srcM.Width,
                    Attachment = srcM.Attachment,
                    Color = srcM.Color
                };
            }
            return null;
        }

        /// <summary>Позиция текстового объекта внутри окна выбора.</summary>
        private static bool PositionInWindow(Entity ent, double minX, double minY, double maxX, double maxY)
        {
            Point3d p;
            if (ent is DBText) p = ((DBText)ent).Position;
            else if (ent is MText) p = ((MText)ent).Location;
            else return false;
            return p.X >= minX && p.X <= maxX && p.Y >= minY && p.Y <= maxY;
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
        /// Создание стандартных слоёв NCS_* при отсутствии (видение
        /// пользователя); существующие — счёт «уже существует».
        /// Паттерн создания — как в NCS_PDF_LAYER_CLEAN (PdfLayerCommands).
        /// </summary>
        private static void EnsureStandardLayers(Database db, Transaction tr, Report rep)
        {
            var lt = tr.GetObject(db.LayerTableId, OpenMode.ForWrite) as LayerTable;
            if (lt == null)
            {
                rep.Add(CommandName + ": нет таблицы слоёв");
                return;
            }
            string[] names = { LayerTexts, LayerDims, LayerLeaders, LayerTables };
            foreach (string name in names)
            {
                if (HasLayer(lt, tr, name))
                {
                    rep.LayersExisted++;
                    continue;
                }
                var rec = new LayerTableRecord { Name = name };
                ObjectId id = lt.Add(rec);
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