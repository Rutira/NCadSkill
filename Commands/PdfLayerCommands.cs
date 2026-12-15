using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using HostMgd.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Runtime; // CommandMethod (nanoCAD SDK)
using Application = HostMgd.ApplicationServices.Application; // разрешение конфликтов

namespace NCadSkill.Commands
{
    /// <summary>
    /// Очистка слоёв «pdf*»: перенос логики двух JScript-скриптов пользователя
    /// (Script_УдалениеПрефиксаPdfИзИмениСлоя.js +
    ///  Script_ПереносСоСлояСПрефиксомPdfНаСлойБезПрефикса.js) на C#.
    /// Запуск: NCS_PDF_LAYER_CLEAN
    ///
    /// Фаза 1 — переименование слоёв, имя которых начинается с префикса
    ///          «pdf» + разделители (регексп JScript: ^[pP][dD][fF][\s\-_]*):
    ///          префикс удаляется; если целевое имя уже занято — слой
    ///          обрабатывается на фазе 2 (перенос объектов).
    /// Фаза 2 — перенос объектов с оставшихся слоёв «pdf*» на «чистые» слои;
    ///          целевой слой создаётся при отсутствии с копированием свойств
    ///          исходного (цвет, тип линий, толщина линии, plot-отрисовка) —
    ///          аналог getOrCreateTargetLayer из JScript.
    /// Покрытие: ModelSpace, все листы (PaperSpace/Layouts), определения
    /// блоков; внешние ссылки (xref/overlay/unloaded) пропускаются — как
    /// IsLayout/IsXRef-пропуск в JScript-скриптах.
    /// Итог: emptied-слои «pdf*» остаются пустыми — рекомендуется ОЧИСТКА (_PURGE),
    /// как рекомендует JScript-скрипт переноса.
    /// </summary>
    public static class PdfLayerCommands
    {
        /// <summary>Имя команды nanoCAD.</summary>
        public const string CommandName = "NCS_PDF_LAYER_CLEAN";

        /// <summary>
        /// Регексп из JScript-скриптов: префикс «pdf» в начале имени
        /// (без учёта регистра) + пробелы/дефисы/подчёркивания после него.
        /// </summary>
        private static readonly Regex PdfPrefix =
            new Regex(@"^[pP][dD][fF][\s\-_]*", RegexOptions.Compiled);

        /// <summary>
        /// Выполняет очистку слоёв «pdf*» текущего чертежа (переименование +
        /// перенос объектов). Печатает отчёт в командную строку и журнал
        /// Diagnostics. Изменяет чертёж (имена слоёв и LayerId объектов) —
        /// откатывается при исключении (транзакция).
        /// </summary>
        [CommandMethod(CommandName)]
        public static void LayerClean()
        {
            Diagnostics.Write(CommandName + ": вызов");
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                Diagnostics.Write(CommandName + ": нет активного документа");
                return; // поведение-охранник: без документа команда молча выходит
            }

            var db = doc.Database;
            if (db == null)
            {
                Diagnostics.Write(CommandName + ": нет базы данных чертежа");
                return;
            }

            int renamedCount = 0; // слоёв переименовано (фаза 1)
            int movedCount = 0;   // объектов перенесено (фаза 2)
            int createdCount = 0; // целевых слоёв создано (фаза 2)
            var report = new StringBuilder();

            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lt = tr.GetObject(db.LayerTableId, OpenMode.ForWrite) as LayerTable;
                    if (lt == null)
                    {
                        Diagnostics.Write(CommandName + ": нет таблицы слоёв");
                        doc.Editor.WriteMessage("\n{0}: ошибка — нет таблицы слоёв\n", CommandName);
                    }
                    else
                    {
                        // Снимок таблицы слоёв: имя -> ObjectId (коллизии; регистронезависимо,
                        // как в CAD-таблицах). allIds — стабильный порядок обхода.
                        var nameToId = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                        var allIds = new List<ObjectId>();
                        foreach (ObjectId id in lt)
                        {
                            allIds.Add(id);
                            var ltr = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                            if (ltr != null && !nameToId.ContainsKey(ltr.Name))
                                nameToId[ltr.Name] = id;
                        }

                        // ---------- Фаза 1: переименование (логика Script_УдалениеПрефиксаPdfИзИмениСлоя) ----------
                        foreach (ObjectId id in allIds)
                        {
                            var ltr = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                            if (ltr == null) continue;
                            string oldName = ltr.Name;
                            if (!PdfPrefix.IsMatch(oldName)) continue;

                            string newName = PdfPrefix.Replace(oldName, "").Trim();
                            if (newName.Length == 0)
                            {
                                // Имя после очистки стало пустым — JScript тоже пропускает
                                report.AppendLine("  Пропущен слой «" + oldName + "»: имя после очистки пустое");
                                continue;
                            }
                            if (nameToId.ContainsKey(newName))
                            {
                                // Целевое имя уже занято — объекты будут перенесены на фазе 2
                                report.AppendLine("  Слой «" + oldName + "»: целевое имя «" + newName +
                                    "» уже существует — перенос объектов на фазе 2");
                                continue;
                            }

                            ltr.UpgradeOpen();
                            ltr.Name = newName; // SymbolTableRecord.Name — «на чтение и запись» (подтв. по докам SDK)
                            nameToId.Remove(oldName);
                            nameToId[newName] = id;
                            renamedCount++;
                            report.AppendLine("  Слой переименован: " + oldName + " -> " + newName);
                        }

                        // ---------- Фаза 2: перенос объектов (логика Script_ПереносСоСлояСПрефиксомPdfНаСлойБезПрефикса) ----------
                        // Источники: слои, которые ВСЁ ЕЩЁ соответствуют паттерну после фазы 1
                        // (коллизии имён или leftovers вида «pdf-pdf-1» — однопроходность, как в JScript).
                        var sourceIds = new HashSet<ObjectId>();
                        var targetBySource = new Dictionary<ObjectId, ObjectId>();
                        foreach (ObjectId id in allIds)
                        {
                            var ltr = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                            if (ltr == null) continue;
                            if (!PdfPrefix.IsMatch(ltr.Name)) continue;

                            string cleanName = PdfPrefix.Replace(ltr.Name, "").Trim();
                            if (cleanName.Length == 0) continue; // целевого имени нет — пропуск

                            ObjectId targetId;
                            if (nameToId.TryGetValue(cleanName, out targetId) &&
                                !targetId.IsNull && targetId != id)
                            {
                                targetBySource[id] = targetId; // целевой слой уже существует
                            }
                            else
                            {
                                // Создание целевого слоя с копированием свойств источника
                                // (аналог getOrCreateTargetLayer: color/Linetype/Lineweight/Plottable)
                                var srcRec = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                                var newRec = new LayerTableRecord();
                                newRec.Name = cleanName;
                                if (srcRec != null)
                                {
                                    newRec.Color = srcRec.Color;
                                    newRec.LinetypeObjectId = srcRec.LinetypeObjectId;
                                    newRec.LineWeight = srcRec.LineWeight;
                                    newRec.IsPlottable = srcRec.IsPlottable;
                                }
                                targetId = lt.Add(newRec);
                                tr.AddNewlyCreatedDBObject(newRec, true);
                                nameToId[cleanName] = targetId;
                                createdCount++;
                                targetBySource[id] = targetId;
                                report.AppendLine("  Создан целевой слой: " + cleanName +
                                    " (копия свойств слоя «" + ltr.Name + "»)");
                            }
                            sourceIds.Add(id);
                        }

                        if (sourceIds.Count > 0)
                        {
                            var movedPerSource = new Dictionary<ObjectId, int>();
                            foreach (ObjectId sid in sourceIds) movedPerSource[sid] = 0;

                            // Перебор всех BlockTableRecord: ModelSpace, листы, определения блоков.
                            // Xref/overlay/unloaded пропускаются (аналог !IsLayout && !IsXRef в JScript;
                            // пространства уже покрыты перебором всей BlockTable по одному разу).
                            var blockTable = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                            if (blockTable != null)
                            {
                                foreach (ObjectId btId in blockTable)
                                {
                                    var btr = tr.GetObject(btId, OpenMode.ForRead) as BlockTableRecord;
                                    if (btr == null) continue;
                                    if (btr.IsFromExternalReference ||
                                        btr.IsFromOverlayReference ||
                                        btr.IsUnloaded) continue;

                                    foreach (ObjectId entId in btr)
                                    {
                                        var ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                                        if (ent == null) continue;
                                        ObjectId curLayer = ent.LayerId;
                                        if (!sourceIds.Contains(curLayer)) continue;

                                        ObjectId targetId = targetBySource[curLayer];
                                        ent.UpgradeOpen();
                                        ent.LayerId = targetId;
                                        movedCount++;
                                        movedPerSource[curLayer]++;
                                    }
                                }
                            }

                            foreach (ObjectId sid in sourceIds)
                            {
                                int cnt = movedPerSource[sid];
                                var rec = tr.GetObject(sid, OpenMode.ForRead) as LayerTableRecord;
                                string sName = rec != null ? rec.Name : "?";
                                report.AppendLine(cnt > 0
                                    ? "  Со слоя «" + sName + "» перенесено объектов: " + cnt +
                                      " (слой опустел — рекомендуется ОЧИСТКА/_PURGE)"
                                    : "  Со слоя «" + sName + "» перенесено объектов: 0 (слой уже пуст)");
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex) // полное имя: Teigha.Runtime.Exception конфликтует с System.Exception
            {
                Diagnostics.Write(CommandName + ": ОШИБКА: " + ex.Message);
                doc.Editor.WriteMessage("\n{0}: ошибка — {1}\n", CommandName, ex.Message);
                return;
            }

            doc.Editor.WriteMessage("\n--- {0}: очистка слоёв «pdf*» ---\n", CommandName);
            if (report.Length > 0)
                doc.Editor.WriteMessage("\n{0}", report.ToString());
            doc.Editor.WriteMessage(
                "\nПереименовано слоёв: {0}; перенесено объектов: {1}; создано слоёв: {2}.\n",
                renamedCount, movedCount, createdCount);
            doc.Editor.WriteMessage("----------------------------------------\n");

            Diagnostics.Write(CommandName + ": OK, переименовано=" + renamedCount +
                ", перенесено объектов=" + movedCount + ", создано слоёв=" + createdCount +
                (report.Length > 0 ? "; детали:\n" + report.ToString() : ""));
        }
    }
}