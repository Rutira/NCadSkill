using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Forms;
using HostMgd.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Geometry; // Point3d (окно выбора — угры GetCorner)
using Teigha.Runtime;
using NCadSkill.Forms;
using Application = HostMgd.ApplicationServices.Application; // разрешение конфликтов

namespace NCadSkill.Commands
{
    /// <summary>
    /// Шаги 4+6 роадмапа pdf-recognition-plan: NCS_PDF_RECOGNIZE_DLG — модальная
    /// WinForms-форма настроек распознавания + интеграция со встроенным импортом
    /// PDF («Файл -&gt; Импорт PDF...» = PDFIMPORT) + ядра распознавания:
    /// шаг 5 (надписи — RecognizeTextCore) и шаг 6 (размеры/выноски/штриховки/
    /// таблицы — RecognizeObjectsCore, блоки/группы — RecognizeGroupsCore).
    /// Поток команды:
    /// 1. Подсчёт найденного по типам объектов (ModelSpace, только чтение);
    /// 2. Модальная форма настроек (Forms/RecognizeSettingsForm): область,
    ///    checkbox'ы типов, Y/N редакция, предобработка, Y/N блоки/группы и цвет;
    /// 3. Ветки: «Распознать» (очередь предобработки + ядра 5–7), «Отмена»,
    ///    «PDFIMPORT»;
    /// 4. Ядра распознавания: NCS_*-слои (шаги 5–6), блоки/группы (шаг 7);
    ///    автономные команды NCS_PDF_RECOGNIZE_TEXT/OBJECTS/GROUPS.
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
        /// выбранный пользователем сценарий (шаги 4–6 роадмапа).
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
                bool pedit = form.PeditRequested;
                bool boundary = form.BoundaryRequested;
                bool groupsRequested = form.GroupsRequested;
                bool colorControlRequested = form.ColorControlRequested;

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

                // 4. Ветка «Распознать»: настройки + Y/N сохранение редакции.
                var sb = new StringBuilder();
                sb.Append(CommandName + ": настройки: область=" +
                    (areaIsWindow ? "окно выбора (угры запрашиваются ОДИН раз на поток — шаг 6)" : "весь чертёж (ModelSpace)"));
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
                sb.Append(", предобработка=" + (purge ? "PURGE " : "") + (overkill ? "OVERKILL " : "") +
                    (pedit ? "PEDIT " : "") + (boundary ? "BOUNDARY" : "") +
                    (!purge && !overkill && !pedit && !boundary ? "нет" : ""));
                sb.Append(", блоки/группы=" + (groupsRequested ? "да" : "нет") +
                    ", контроль цвета=" + (groupsRequested && colorControlRequested ? "да" : "нет"));
                Diagnostics.Write(sb.ToString());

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

                // 4b. Область «окно выбора»: угры запрашиваются ОДИН раз на уровне
                // команды для всего потока распознавания (шаг 6: ядра шага 5 и 6
                // получают пресет — без повторных приглашений углов). ESC = отмена.
                double wMinX = double.MinValue, wMinY = double.MinValue;
                double wMaxX = double.MaxValue, wMaxY = double.MaxValue;
                if (areaIsWindow)
                {
                    string msg1 = "NCS: угол 1 области распознавания (ESC - отмена распознавания)";
                    string msg2 = "NCS: угол 2 области распознавания";
                    var r1 = doc.Editor.GetCorner(msg1, Point3d.Origin);
                    if (r1.Status.ToString() != "OK")
                    {
                        Diagnostics.Write(CommandName + ": окно выбора — угол 1 не задан (ESC) — распознавание отменено, примитивы не изменялись");
                        doc.Editor.WriteMessage("\n{0}: распознавание отменено (окно выбора не задано)\n", CommandName);
                        Diagnostics.Write(CommandName + ": OK (отмена)");
                        return;
                    }
                    var r2 = doc.Editor.GetCorner(msg2, r1.Value);
                    if (r2.Status.ToString() != "OK")
                    {
                        Diagnostics.Write(CommandName + ": окно выбора — угол 2 не задан (ESC) — распознавание отменено, примитивы не изменялись");
                        doc.Editor.WriteMessage("\n{0}: распознавание отменено (окно выбора не задано)\n", CommandName);
                        Diagnostics.Write(CommandName + ": OK (отмена)");
                        return;
                    }
                    wMinX = Math.Min(r1.Value.X, r2.Value.X);
                    wMaxX = Math.Max(r1.Value.X, r2.Value.X);
                    wMinY = Math.Min(r1.Value.Y, r2.Value.Y);
                    wMaxY = Math.Max(r1.Value.Y, r2.Value.Y);
                    Diagnostics.Write(CommandName + ": окно выбора задано один раз для потока распознавания [" +
                        wMinX + "," + wMinY + ".." + wMaxX + "," + wMaxY + "]");
                }

                // 4c. Предобработка (опции потока распознавания): ЕДИНАЯ точка
                // постановки в очередь для всего потока (цепочка по дополнению
                // видения сессии 7: PURGE -> OVERKILL -> PEDIT -> BOUNDARY;
                // PEDIT/BOUNDARY — шаг 6). Встроенные команды выполняются после
                // завершения текущей команды (очередь SendStringToExecute — скилл §8).
                var preOpts = new RecognizeObjectsCore.Options
                {
                    Purge = purge,
                    Overkill = overkill,
                    Pedit = pedit,
                    Boundary = boundary
                };
                if (preOpts.Purge || preOpts.Overkill || preOpts.Pedit || preOpts.Boundary)
                {
                    var preRep = new RecognizeObjectsCore.Report();
                    RecognizeObjectsCore.QueuePreprocessing(doc, preOpts, preRep);
                    foreach (string line in preRep.Lines)
                        Diagnostics.Write(line);
                }

                // 5. Ядро распознавания надписей (шаг 5 роадмапа).
                // Purge/Overkill НЕ передаются: предобработка поставлена в очередь
                // на уровне потока (4c) — без дублирования вызовов.
                if (texts)
                {
                    var coreOpts = new RecognizeTextCore.Options
                    {
                        WindowArea = areaIsWindow,
                        UsePresetWindow = areaIsWindow,
                        PresetMinX = wMinX,
                        PresetMinY = wMinY,
                        PresetMaxX = wMaxX,
                        PresetMaxY = wMaxY,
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

                // 5b. Ядро распознавания остальных типов (шаг 6 роадмапа):
                // размеры/выноски/штриховки/таблицы -> NCS_РАЗМЕРЫ/NCS_Выноски/
                // NCS_Таблицы/NCS_Штриховки (deep clone + удаление исходных).
                if (dims || leaders || hatches || tables)
                {
                    var objOpts = new RecognizeObjectsCore.Options
                    {
                        WindowArea = areaIsWindow,
                        UsePresetWindow = areaIsWindow,
                        PresetMinX = wMinX,
                        PresetMinY = wMinY,
                        PresetMaxX = wMaxX,
                        PresetMaxY = wMaxY,
                        Dims = dims,
                        Leaders = leaders,
                        Hatches = hatches,
                        Tables = tables
                    };
                    var objRep = RecognizeObjectsCore.RunObjectRecognition(doc, objOpts);
                    foreach (string line in objRep.Lines)
                        Diagnostics.Write(line);
                    doc.Editor.WriteMessage(
                        "\n{0}: распознано объектов: размеры создано={1}, удалено={2}, пропущено={3}; " +
                        "выноски создано={4}, удалено={5}, пропущено={6}; штриховки создано={7}, удалено={8}, пропущено={9}; " +
                        "таблицы создано={10}, удалено={11}, пропущено={12}; слоёв создано={13}, уже={14}\n",
                        CommandName, objRep.DimsCreated, objRep.DimsErased, objRep.DimsSkipped,
                        objRep.LeadersCreated, objRep.LeadersErased, objRep.LeadersSkipped,
                        objRep.HatchesCreated, objRep.HatchesErased, objRep.HatchesSkipped,
                        objRep.TablesCreated, objRep.TablesErased, objRep.TablesSkipped,
                        objRep.LayersCreated, objRep.LayersExisted);
                    if (objRep.WindowAborted)
                        Diagnostics.Write(CommandName + ": распознавание объектов отменено (окно выбора не задано)");
                }
                else
                {
                    Diagnostics.Write(CommandName + ": типы [размеры/выноски/штриховки/таблицы] не выбраны — ядро шага 6 не выполнялось");
                }

                // 5c. Группировка шага 7 выполняется ПОСЛЕ переноса распознанных
                // объектов; ядро исключает их классы и NCS_*-слои из кластеров.
                // Область окна шага 7 пока не поддерживается — сканируется весь ModelSpace.
                if (groupsRequested)
                {
                    if (areaIsWindow)
                        Diagnostics.Write(CommandName + ": шаг 7: область окна не поддерживается — используется весь ModelSpace");
                    var groupsOpts = new RecognizeGroupsCore.Options
                    {
                        ColorControl = colorControlRequested,
                        GridCell = 100.0,
                        MinCluster = 2,
                        EnterpriseRules = true
                    };
                    var groupsRep = RecognizeGroupsCore.RunGroupRecognition(doc, groupsOpts);
                    foreach (string line in groupsRep.Lines)
                        Diagnostics.Write(line);
                }
                else
                {
                    Diagnostics.Write(CommandName + ": блоки/группы не запрошены — ядро шага 7 не выполнялось");
                }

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
        /// Автономная команда ядра распознавания остальных типов объектов
        /// (шаг 6 роадмапа): вся область ModelSpace, все четыре типа
        /// (размеры/выноски/штриховки/таблицы), без предобработки — для
        /// headless-проверок и прямого вызова; настройки потока распознавания —
        /// через NCS_PDF_RECOGNIZE_DLG (форма шага 4).
        /// </summary>
        [CommandMethod(RecognizeObjectsCore.CommandName)]
        public static void PdfRecognizeObjects()
        {
            Diagnostics.Write(RecognizeObjectsCore.CommandName + ": вызов");
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                Diagnostics.Write(RecognizeObjectsCore.CommandName + ": нет активного документа");
                return; // поведение-охранник: без документа команда молча выходит
            }
            var rep = RecognizeObjectsCore.RunObjectRecognition(doc, new RecognizeObjectsCore.Options());
            foreach (string line in rep.Lines)
                Diagnostics.Write(line);
            doc.Editor.WriteMessage(
                "\n{0}: распознано объектов: размеры создано={1}, удалено={2}, пропущено={3}; " +
                "выноски создано={4}, удалено={5}, пропущено={6}; штриховки создано={7}, удалено={8}, пропущено={9}; " +
                "таблицы создано={10}, удалено={11}, пропущено={12}; слоёв создано={13}, уже={14}\n",
                RecognizeObjectsCore.CommandName, rep.DimsCreated, rep.DimsErased, rep.DimsSkipped,
                rep.LeadersCreated, rep.LeadersErased, rep.LeadersSkipped,
                rep.HatchesCreated, rep.HatchesErased, rep.HatchesSkipped,
                rep.TablesCreated, rep.TablesErased, rep.TablesSkipped,
                rep.LayersCreated, rep.LayersExisted);
            Diagnostics.Write(RecognizeObjectsCore.CommandName + ": OK");
        }

        /// <summary>
        /// Автономная команда распознавания блоков/групп (шаг 7): вся область
        /// ModelSpace; настройки потока задаются через форму распознавания.
        /// </summary>
        [CommandMethod(RecognizeGroupsCore.CommandName)]
        public static void PdfRecognizeGroups()
        {
            Diagnostics.Write(RecognizeGroupsCore.CommandName + ": вызов");
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                Diagnostics.Write(RecognizeGroupsCore.CommandName + ": нет активного документа");
                return;
            }

            try
            {
                var rep = RecognizeGroupsCore.RunGroupRecognition(doc, new RecognizeGroupsCore.Options());
                foreach (string line in rep.Lines)
                    Diagnostics.Write(line);
                Diagnostics.Write(RecognizeGroupsCore.CommandName + ": OK");
                doc.Editor.WriteMessage("\n{0}: OK\n", RecognizeGroupsCore.CommandName);
            }
            catch (System.Exception ex)
            {
                Diagnostics.Write(RecognizeGroupsCore.CommandName + ": ОШИБКА: " + ex.Message);
                doc.Editor.WriteMessage("\n{0}: ошибка — {1}\n", RecognizeGroupsCore.CommandName, ex.Message);
            }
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