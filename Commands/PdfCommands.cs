using System;
using System.IO;
using System.Text;
using HostMgd.ApplicationServices;
using HostMgd.EditorInput;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using Teigha.Runtime; // CommandMethod (nanoCAD SDK)
using Application = HostMgd.ApplicationServices.Application; // разрешение конфликтов

namespace NCadSkill.Commands
{
    /// <summary>
    /// Диагностика подложек (в том числе PDF) текущего чертежа — NCS_PDF_INFO;
    /// привязка PDF-файла как подложки (PdfDefinition + PdfReference) — NCS_PDF_ATTACH.
    /// </summary>
    public static class PdfCommands
    {
        /// <summary>Имя команды диагностики подложек.</summary>
        public const string CommandName = "NCS_PDF_INFO";

        /// <summary>Имя команды привязки PDF-подложки (роадмап, шаг 3).</summary>
        public const string AttachCommandName = "NCS_PDF_ATTACH";

        /// <summary>
        /// Печатает в командную строку и журнал Diagnostics сведения обо всех
        /// подложках чертежа (PdfReference и прочие UnderlayReference):
        /// файл-источник, лист, положение, размеры, видимость и свойства
        /// определения подложки (PdfDefinition.ActiveFileName и пр.).
        /// Нулевой риск: только чтение, без изменения чертежа.
        /// </summary>
        [CommandMethod(CommandName)]
        public static void PdfInfo()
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

            int totalCount = 0; // все подложки любого типа
            int pdfCount = 0;   // из них PDF
            var report = new StringBuilder();

            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var blockTable = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                    if (blockTable != null)
                    {
                        // Перебираем все пространства (ModelSpace и все Layouts).
                        foreach (ObjectId btId in blockTable)
                        {
                            var btr = tr.GetObject(btId, OpenMode.ForRead) as BlockTableRecord;
                            if (btr == null) continue;

                            foreach (ObjectId entId in btr)
                            {
                                var ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                                if (ent == null) continue;
                                var ur = ent as UnderlayReference;
                                if (ur == null) continue;

                                totalCount++;
                                bool isPdf = ent is PdfReference;
                                if (isPdf) pdfCount++;

                                report.AppendLine(string.Format(
                                    "[{0}] Пространство: {1}, тип: {2}",
                                    totalCount, btr.Name, ent.GetType().Name));
                                report.AppendLine("  Файл подложки: " + ur.Path);
                                report.AppendLine("  Лист: " + ur.NameOfSheet);
                                report.AppendLine(string.Format(
                                    "  Позиция: ({0:0.##}, {1:0.##}, {2:0.##}), размеры: {3:0.##} x {4:0.##}, поворот: {5:0.##} град.",
                                    ur.Position.X, ur.Position.Y, ur.Position.Z,
                                    ur.Width, ur.Height, ur.Rotation * 180.0 / Math.PI));
                                report.AppendLine(string.Format(
                                    "  Отображается: {0}, обрезана: {1}, монохром: {2}",
                                    ur.IsOn ? "да" : "нет",
                                    ur.IsClipped ? "да" : "нет",
                                    ur.Monochrome ? "да" : "нет"));

                                // Свойства определения подложки (PdfDefinition и пр.).
                                if (!ur.DefinitionId.IsNull)
                                {
                                    var def = tr.GetObject(ur.DefinitionId, OpenMode.ForRead) as UnderlayDefinition;
                                    if (def != null)
                                    {
                                        report.AppendLine(string.Format(
                                            "  Определение ({0}): ActiveFileName={1}, SourceFileName={2}, загружена={3}, элемент={4}",
                                            def.GetType().Name, def.ActiveFileName, def.SourceFileName,
                                            def.Loaded ? "да" : "нет", def.ItemName));
                                    }
                                }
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

            doc.Editor.WriteMessage("\n--- {0}: подложки чертежа ---\n", CommandName);
            if (totalCount == 0)
            {
                doc.Editor.WriteMessage("Подложки не найдены (в том числе PDF: 0).\n");
            }
            else
            {
                doc.Editor.WriteMessage("\n{0}", report.ToString());
                doc.Editor.WriteMessage("\nВсего подложек: {0}, из них PDF: {1}.\n",
                    totalCount, pdfCount);
            }
            doc.Editor.WriteMessage("----------------------------------------\n");

            Diagnostics.Write(CommandName + ": OK, всего подложек=" + totalCount +
                ", PDF=" + pdfCount +
                (totalCount > 0 ? "; детали:\n" + report.ToString() : ""));
        }

        /// <summary>
        /// NCS_PDF_ATTACH — привязка PDF-файла как подложки чертежа
        /// (роадмап pdf-recognition-plan, шаг 3): PdfDefinition хранится в
        /// словаре определений подложек (словарь именованных объектов, ключ
        /// словаря — UnderlayDefinition.GetDictionaryKey(typeof(PdfDefinition))),
        /// PdfReference добавляется в ModelSpace. Путь к PDF запрашивается
        /// приглашением Editor.GetFileNameForOpen (PreferCommandLine=true —
        /// при FILEDIA=0 ввод имени из командной строки; иначе штатный диалог).
        /// Повторная привязка того же файла переиспользует определение.
        /// Самопроверка: после привязки вызывается NCS_PDF_INFO (журнал +
        /// командная строка) — подтверждение появления подложки PDF=1.
        /// </summary>
        [CommandMethod(AttachCommandName)]
        public static void PdfAttach()
        {
            Diagnostics.Write(AttachCommandName + ": вызов");
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                Diagnostics.Write(AttachCommandName + ": нет активного документа");
                return; // поведение-охранник: без документа команда молча выходит
            }

            var db = doc.Database;
            if (db == null)
            {
                Diagnostics.Write(AttachCommandName + ": нет базы данных чертежа");
                return;
            }

            // 1. Приглашение к выбору PDF-файла (командная строка при FILEDIA=0, иначе диалог).
            string? pdfPath = null;
            try
            {
                var opts = new PromptOpenFileOptions("\nУкажите PDF-файл для привязки: ");
                opts.Filter = "PDF файлы (*.pdf)|*.pdf|Все файлы (*.*)|*.*||";
                opts.PreferCommandLine = true;
                var res = doc.Editor.GetFileNameForOpen(opts);
                if (res != null && res.Status == PromptStatus.OK)
                    pdfPath = res.StringResult;
            }
            catch (System.Exception ex)
            {
                Diagnostics.Write(AttachCommandName + ": ошибка приглашения файла: " + ex.Message);
            }

            if (string.IsNullOrEmpty(pdfPath))
            {
                Diagnostics.Write(AttachCommandName + ": файл не выбран (пустой путь) — выход");
                doc.Editor.WriteMessage("\n{0}: файл не выбран\n", AttachCommandName);
                return;
            }
            if (!pdfPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                Diagnostics.Write(AttachCommandName + ": ОШИБКА — файл не PDF: " + pdfPath);
                doc.Editor.WriteMessage("\n{0}: ошибка — файл не PDF\n", AttachCommandName);
                return;
            }
            if (!File.Exists(pdfPath))
            {
                Diagnostics.Write(AttachCommandName + ": ОШИБКА — файл не существует: " + pdfPath);
                doc.Editor.WriteMessage("\n{0}: ошибка — файл не существует\n", AttachCommandName);
                return;
            }

            int createdDefs = 0; // создано определений
            int reusedDefs = 0;  // переиспользовано определений
            string? entryKey = null;

            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    // Словарь именованных объектов -> словарь определений подложек.
                    var namedDict = tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite) as DBDictionary;
                    if (namedDict == null)
                    {
                        Diagnostics.Write(AttachCommandName + ": ОШИБКА — нет словаря именованных объектов");
                        doc.Editor.WriteMessage("\n{0}: ошибка — нет словаря именованных объектов\n", AttachCommandName);
                        return;
                    }

                    Type defType = typeof(PdfDefinition);
                    // Фактическая сигнатура — по значению (ref в доках — артефакт VB-декомпиляции).
                    string dictKey = UnderlayDefinition.GetDictionaryKey(defType);
                    DBDictionary? defDict = null;
                    if (namedDict.Contains(dictKey))
                        defDict = tr.GetObject(namedDict.GetAt(dictKey), OpenMode.ForWrite) as DBDictionary;
                    if (defDict == null)
                    {
                        defDict = new DBDictionary();
                        namedDict.SetAt(dictKey, defDict);
                        tr.AddNewlyCreatedDBObject(defDict, true);
                        Diagnostics.Write(AttachCommandName + ": создан словарь определений подложек: " + dictKey);
                    }

                    // Ключ записи — от имени файла; тот же файл -> переиспользование определения.
                    string baseKey = "PDFDEF_" + MakeKeySafe(Path.GetFileNameWithoutExtension(pdfPath));
                    entryKey = baseKey;
                    int suffix = 1;
                    ObjectId defId = ObjectId.Null;
                    if (defDict.Contains(entryKey))
                    {
                        var exist = tr.GetObject(defDict.GetAt(entryKey), OpenMode.ForRead) as UnderlayDefinition;
                        if (exist != null && exist.SourceFileName != null &&
                            string.Equals(exist.SourceFileName, pdfPath, StringComparison.OrdinalIgnoreCase))
                        {
                            defId = exist.Id; // переиспользование (тот же файл уже привязан определением)
                            reusedDefs++;
                        }
                        else
                        {
                            while (defDict.Contains(entryKey))
                            {
                                entryKey = baseKey + "_" + (++suffix);
                            }
                        }
                    }
                    if (defId.IsNull)
                    {
                        var def = new PdfDefinition();
                        def.SourceFileName = pdfPath;
                        defDict.SetAt(entryKey, def);
                        tr.AddNewlyCreatedDBObject(def, true);
                        defId = def.Id;
                        createdDefs++;
                    }

                    // Ссылка-подложка в ModelSpace (v1: всегда ModelSpace).
                    var blockTable = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                    ObjectId spaceId = ObjectId.Null;
                    if (blockTable != null)
                    {
                        foreach (ObjectId btId in blockTable)
                        {
                            var btr = tr.GetObject(btId, OpenMode.ForRead) as BlockTableRecord;
                            if (btr != null && btr.Name == "*Model_Space")
                            {
                                spaceId = btId;
                                break;
                            }
                        }
                    }
                    if (spaceId.IsNull)
                    {
                        Diagnostics.Write(AttachCommandName + ": ОШИБКА — нет ModelSpace");
                        doc.Editor.WriteMessage("\n{0}: ошибка — нет ModelSpace\n", AttachCommandName);
                        return; // транзакция откатывается (dispose без Commit)
                    }

                    var space = tr.GetObject(spaceId, OpenMode.ForWrite) as BlockTableRecord;
                    if (space == null)
                    {
                        Diagnostics.Write(AttachCommandName + ": ОШИБКА — ModelSpace не открыт");
                        doc.Editor.WriteMessage("\n{0}: ошибка — ModelSpace не открыт\n", AttachCommandName);
                        return; // транзакция откатывается (dispose без Commit)
                    }
                    var reference = new PdfReference();
                    reference.DefinitionId = defId;
                    reference.Position = new Point3d(0, 0, 0);
                    space.AppendEntity(reference);
                    tr.AddNewlyCreatedDBObject(reference, true);
                    tr.Commit();
                }
            }
            catch (System.Exception ex) // полное имя: Teigha.Runtime.Exception конфликтует с System.Exception
            {
                Diagnostics.Write(AttachCommandName + ": ОШИБКА: " + ex.Message);
                doc.Editor.WriteMessage("\n{0}: ошибка — {1}\n", AttachCommandName, ex.Message);
                return;
            }

            doc.Editor.UpdateScreen();

            // Самопроверка (роадмап, шаг 3): NCS_PDF_INFO подтверждает появление подложки.
            Diagnostics.Write(AttachCommandName + ": привязан файл=" + pdfPath +
                ", создано определений=" + createdDefs + ", переиспользовано=" + reusedDefs +
                ", ключ записи=" + entryKey + "; самопроверка NCS_PDF_INFO:");
            PdfInfo();
            Diagnostics.Write(AttachCommandName + ": OK, файл=" + pdfPath + ", ключ=" + entryKey);
            doc.Editor.WriteMessage(
                "\n{0}: PDF-подложка привязана: {1}\nСамопроверка (NCS_PDF_INFO) — выше в командной строке.\n",
                AttachCommandName, pdfPath);
        }

        /// <summary>
        /// Делает имя файла безопасным ключом записи словаря: только латиница,
        /// цифры, «_» и «-»; прочие символы (включая кириллицу) заменяются на «_».
        /// </summary>
        private static string MakeKeySafe(string name)
        {
            if (string.IsNullOrEmpty(name)) return "NONAME";
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                          (c >= '0' && c <= '9') || c == '_' || c == '-';
                sb.Append(ok ? c : '_');
            }
            if (sb.Length > 200) sb.Length = 200;
            string result = sb.ToString();
            return result.Length == 0 ? "NONAME" : result;
        }
    }
}