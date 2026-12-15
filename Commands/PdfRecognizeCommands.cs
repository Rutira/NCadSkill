using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Forms;
using HostMgd.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Runtime;
using NCadSkill.Forms;
using Application = HostMgd.ApplicationServices.Application; // разрешение конфликтов

namespace NCadSkill.Commands
{
    /// <summary>
    /// Шаг 4 роадмапа pdf-recognition-plan: NCS_PDF_RECOGNIZE_DLG — скелет
    /// модальной WinForms-формы настроек распознавания + интеграция со
    /// встроенным импортом PDF («Файл -&gt; Импорт PDF...» = PDFIMPORT).
    /// Поток команды:
    /// 1. Подсчёт найденного по типам объектов (ModelSpace, только чтение);
    /// 2. Модальная форма настроек (Forms/RecognizeSettingsForm): область,
    ///    checkbox'ы типов, счётчики, источник SHX, Y/N сохранение редакции;
    /// 3. Ветки: «Распознать» (OK — сохранение редакции при Y + скелет-лог),
    ///    «Отмена», «PDFIMPORT» (вызов встроенного импорта);
    /// 4. Ядро распознавания — шаги 5–7 роадмапа (в скелете примитивы не
    ///    изменяются — нулевой риск для чертежа).
    /// </summary>
    public static class PdfRecognizeCommands
    {
        /// <summary>Имя команды настройки распознавания.</summary>
        public const string CommandName = "NCS_PDF_RECOGNIZE_DLG";

        /// <summary>
        /// Имя встроенной команды распознавания SHX («Импорт» -&gt;
        /// «Распознать текст SHX», дополнение видения сессии 7). Открытый
        /// пункт №5 плана: имя НЕ определено (файловый скан меню-файлов,
        /// nCadBase.cfg, Ribbon-XML, CHM-справки и бинарных DLL nanoCAD
        /// 25.0 имени не дал — зафиксировано в agents/pdf-recognition-plan.md).
        /// Пустая строка = «уточняется»; заполнить после определения (форма
        /// настроек отображает имя как источник распознавания текста).
        /// </summary>
        public const string ShxRecognizeCommandName = "";

        /// <summary>
        /// Открывает модальную форму настроек распознавания PDF и выполняет
        /// выбранный пользователем сценарий (скелет шага 4 роадмапа).
        /// </summary>
        [CommandMethod(CommandName)]
        public static void PdfRecognizeDlg()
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

            // 1. Счётчики найденного по типам (ModelSpace; только чтение).
            var counts = CountModelSpaceObjects(db);
            Diagnostics.Write(CommandName + ": счётчики ModelSpace: надписи=" + counts["texts"] +
                ", размеры=" + counts["dims"] + ", выноски=" + counts["leaders"] +
                ", штриховки=" + counts["hatches"] + ", таблицы=" + counts["tables"]);

            // 2. Модальная форма настроек.
            string docName = doc.Name ?? string.Empty;
            string shxDisplay = string.IsNullOrEmpty(ShxRecognizeCommandName)
                ? "уточняется (открытый пункт №5 плана)"
                : ShxRecognizeCommandName;

            using (var form = new RecognizeSettingsForm(docName, counts, shxDisplay))
            {
                DialogResult result;
                try
                {
                    result = form.ShowDialog();
                }
                catch (System.Exception ex) // полное имя: Teigha.Runtime.Exception конфликтует
                {
                    Diagnostics.Write(CommandName + ": ОШИБКА формы: " + ex.Message);
                    doc.Editor.WriteMessage("\n{0}: ошибка формы — {1}\n", CommandName, ex.Message);
                    return;
                }

                // Считывание отметок формы ДО Dispose (using-область).
                bool importRequested = form.PdfImportRequested;
                bool areaIsWindow = form.AreaIsWindow;
                bool texts = form.TextsChecked;
                bool dims = form.DimsChecked;
                bool leaders = form.LeadersChecked;
                bool hatches = form.HatchesChecked;
                bool tables = form.TablesChecked;
                bool shx = form.UseShxSource;
                bool saveRevision = form.SaveRevisionChecked;
                bool purge = form.PurgeRequested;
                bool overkill = form.OverkillRequested;

                // 3а. Ветка «PDFIMPORT» — интеграция со встроенным импортом
                // («Файл -&gt; Импорт PDF...»): вызов встроенной команды.
                if (importRequested)
                {
                    Diagnostics.Write(CommandName + ": запрошен встроенный импорт PDF (PDFIMPORT)");
                    try
                    {
                        // .NET-аналог COM-SendCommand (скилл §8): SendStringToExecute
                        // (сигнатура по докам ncNET_ref: string command, bool activate,
                        // bool wrapUpInactiveDoc, bool echoCommand). «ref» в VB-доках —
                        // артефакт декомпиляции (тот же паттерн, что GetDictionaryKey
                        // в сессии 7): фактически строка передаётся ПО ЗНАЧению —
                        // подтверждено компилятором (CS1615 при ref).
                        doc.SendStringToExecute("PDFIMPORT", false, false, true);
                    }
                    catch (System.Exception ex)
                    {
                        Diagnostics.Write(CommandName + ": ОШИБКА вызова PDFIMPORT: " + ex.Message);
                    }
                    Diagnostics.Write(CommandName + ": OK (ветка PDFIMPORT)");
                    doc.Editor.WriteMessage("\n{0}: вызван встроенный импорт PDFIMPORT\n", CommandName);
                    return;
                }

                // 3б. Ветка «Отмена» (в т.ч. закрытие по крестику).
                if (result != DialogResult.OK)
                {
                    Diagnostics.Write(CommandName + ": отменено пользователем (результат формы=" + result + ")");
                    doc.Editor.WriteMessage("\n{0}: отменено\n", CommandName);
                    Diagnostics.Write(CommandName + ": OK (отмена)");
                    return;
                }

                // 4. Ветка «Распознать»: настройки + Y/N сохранение редакции
                // + скелет-лог (ядро распознавания — шаги 5–7 роадмапа).
                var sb = new StringBuilder();
                sb.Append(CommandName + ": настройки: область=" +
                    (areaIsWindow ? "окно выбора (плейсхолдер шага 5)" : "весь чертёж (ModelSpace)"));
                var types = new List<string>();
                if (texts) types.Add("надписи(" + counts["texts"] + ")");
                if (dims) types.Add("размеры(" + counts["dims"] + ")");
                if (leaders) types.Add("выноски(" + counts["leaders"] + ")");
                if (hatches) types.Add("штриховки(" + counts["hatches"] + ")");
                if (tables) types.Add("таблицы(" + counts["tables"] + ")");
                sb.Append(", типы=[" + string.Join(",", types.ToArray()) + "]");
                sb.Append(", SHX-источник=" + (shx
                    ? (string.IsNullOrEmpty(ShxRecognizeCommandName)
                        ? "да, команда=уточняется"
                        : "да, команда=" + ShxRecognizeCommandName)
                    : "нет"));
                Diagnostics.Write(sb.ToString());

                if (areaIsWindow)
                    Diagnostics.Write(CommandName + ": окно выбора — два угла запрашиваются ядром распознавания (шаг 5)");

                // Y/N сохранение редакции до распознавания (видение пользователя).
                if (saveRevision)
                {
                    if (!string.IsNullOrEmpty(db.Filename))
                    {
                        db.Save(); // редакция до распознавания (нулевой риск: состояние уже в файле)
                        Diagnostics.Write(CommandName + ": редакция до распознавания сохранена: " + db.Filename);
                    }
                    else
                    {
                        Diagnostics.Write(CommandName + ": редакция: чертёж не сохранён (пустой Filename) — пропуск");
                    }
                }
                else
                {
                    Diagnostics.Write(CommandName + ": редакция: пользователь выбрал НЕ сохранять (N)");
                }

                // 5. Ядро распознавания надписей (шаг 5 роадмапа).
                if (texts)
                {
                    var coreOpts = new RecognizeTextCore.Options
                    {
                        WindowArea = areaIsWindow,
                        Purge = purge,
                        Overkill = overkill,
                        ShxSource = shx
                    };
                    var coreRep = RecognizeTextCore.RunTextRecognition(doc, coreOpts);
                    foreach (string line in coreRep.Lines)
                        Diagnostics.Write(line);
                    doc.Editor.WriteMessage(
                        "\n{0}: распознано надписей: создано={1}, удалено исходных={2}, пропущено на слое={3}; " +
                        "слоёв создано={4}, уже={5}; тексто-подобная геометрия: примитивов={6}, зон={7}\n",
                        CommandName, coreRep.TextsCreated, coreRep.TextsErased, coreRep.TextsSkippedOnLayer,
                        coreRep.LayersCreated, coreRep.LayersExisted, coreRep.TextLikePrimitives, coreRep.TextLikeZones);
                    if (coreRep.WindowAborted)
                        Diagnostics.Write(CommandName + ": распознавание отменено (окно выбора не задано)");
                }
                else
                {
                    Diagnostics.Write(CommandName + ": тип «надписи» не выбран — ядро распознавания не выполнялось");
                }

                var otherTypes = new List<string>();
                if (dims) otherTypes.Add("размеры");
                if (leaders) otherTypes.Add("выноски");
                if (hatches) otherTypes.Add("штриховки");
                if (tables) otherTypes.Add("таблицы");
                if (otherTypes.Count > 0)
                    Diagnostics.Write(CommandName + ": типы [" + string.Join(",", otherTypes.ToArray()) + "] — шаг 6 роадмапа (не реализовано)");

                Diagnostics.Write(CommandName + ": OK");
                doc.Editor.WriteMessage("\n{0}: OK\n", CommandName);
            }
        }

        /// <summary>
        /// Автономная команда ядра распознавания надписей (шаг 5 роадмапа):
        /// вся область ModelSpace, без предобработки/SHX — для headless-проверок
        /// и прямого вызова; настройки потока распознавания — через
        /// NCS_PDF_RECOGNIZE_DLG (форма шага 4).
        /// </summary>
        [CommandMethod(RecognizeTextCore.CommandName)]
        public static void PdfRecognizeText()
        {
            Diagnostics.Write(RecognizeTextCore.CommandName + ": вызов");
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                Diagnostics.Write(RecognizeTextCore.CommandName + ": нет активного документа");
                return; // поведение-охранник: без документа команда молча выходит
            }
            var rep = RecognizeTextCore.RunTextRecognition(doc, new RecognizeTextCore.Options());
            foreach (string line in rep.Lines)
                Diagnostics.Write(line);
            doc.Editor.WriteMessage(
                "\n{0}: распознано надписей: создано={1}, удалено исходных={2}, пропущено на слое={3}; " +
                "слоёв создано={4}, уже={5}; тексто-подобная геометрия: примитивов={6}, зон={7}\n",
                RecognizeTextCore.CommandName, rep.TextsCreated, rep.TextsErased, rep.TextsSkippedOnLayer,
                rep.LayersCreated, rep.LayersExisted, rep.TextLikePrimitives, rep.TextLikeZones);
            Diagnostics.Write(RecognizeTextCore.CommandName + ": OK");
        }

        /// <summary>
        /// Подсчёт объектов типов распознавания в *Model_Space (только
        /// чтение, нулевой риск): надписи (DBText/MText), размеры
        /// (Dimension — базовый класс), выноски (Leader; Multileader в
        /// nanoCAD SDK 25 отсутствует — проверено по метаданным hostdbmgd.dll),
        /// штриховки (Hatch), таблицы (Table).
        /// </summary>
        private static Dictionary<string, int> CountModelSpaceObjects(Database db)
        {
            var counts = new Dictionary<string, int>
            {
                { "texts", 0 }, { "dims", 0 }, { "leaders", 0 }, { "hatches", 0 }, { "tables", 0 }
            };
            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var blockTable = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                    if (blockTable != null)
                    {
                        foreach (ObjectId btId in blockTable)
                        {
                            var btr = tr.GetObject(btId, OpenMode.ForRead) as BlockTableRecord;
                            if (btr == null || btr.Name != "*Model_Space") continue;

                            foreach (ObjectId entId in btr)
                            {
                                var ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                                if (ent == null) continue;
                                if (ent is DBText || ent is MText) counts["texts"]++;
                                else if (ent is Dimension) counts["dims"]++;
                                else if (ent is Leader) counts["leaders"]++;
                                else if (ent is Hatch) counts["hatches"]++;
                                else if (ent is Table) counts["tables"]++;
                            }
                            break;
                        }
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                Diagnostics.Write(CommandName + ": ошибка подсчёта объектов: " + ex.Message);
            }
            return counts;
        }
    }
}