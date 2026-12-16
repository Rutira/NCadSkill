using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace NCadSkill.Forms
{
    /// <summary>
    /// Модальная форма настроек распознавания PDF (роадмап
    /// pdf-recognition-plan, шаги 4+6): выбор области распознавания, checkbox'ы
    /// типов объектов со счётчиками найденного, источник встроенного
    /// распознавания SHX (открытый пункт №5 — имя команды уточняется),
    /// Y/N-сохранение редакции до распознавания, кнопка вызова встроенного
    /// импорта PDFIMPORT («Файл -&gt; Импорт PDF...») и опции предобработки
    /// PURGE/OVERKILL (шаг 5) + PEDIT/BOUNDARY (шаг 6 — «замкните контуры
    /// деталей», дополнение видения сессии 7).
    /// Форма «глупая»: только сбор настроек; журналирование и действия —
    /// на стороне команды (Commands/PdfRecognizeCommands.cs).
    /// Раскладка сессии 10: 560x504 (кнопки client y=461 — якоря протоколов).
    /// </summary>
    public class RecognizeSettingsForm : Form
    {
        // Маркеры для headless-проверки (скилл §8): окно ищется по заголовку,
        // кнопки — по текстовым маркам (ASCII-марка кнопки импорта).
        /// <summary>ASCII-марка в заголовке окна (для EnumWindows-пробы).</summary>
        public const string TitleMark = "NCS_PDF_RECOGNIZE_DLG";

        /// <summary>Текст кнопки подтверждения распознавания.</summary>
        public const string RecognizeButtonText = "Распознать";

        /// <summary>Текст кнопки отмены.</summary>
        public const string CancelButtonText = "Отмена";

        /// <summary>ASCII-марка в тексте кнопки встроенного импорта.</summary>
        public const string PdfImportButtonMark = "PDFIMPORT";

        private readonly RadioButton rbAllSpace;
        private readonly RadioButton rbWindowArea;
        private readonly CheckBox chkTexts;
        private readonly CheckBox chkDims;
        private readonly CheckBox chkLeaders;
        private readonly CheckBox chkHatches;
        private readonly CheckBox chkTables;
        private readonly CheckBox chkShxSource;
        private readonly CheckBox chkSaveRevision;
        private readonly CheckBox chkPurge;
        private readonly CheckBox chkOverkill;
        private readonly CheckBox chkPedit;
        private readonly CheckBox chkBoundary;
        private readonly Button btnPdfImport;
        private readonly Button btnCancel;
        private readonly Button btnRecognize;

        /// <summary>True, если нажата кнопка встроенного импорта PDFIMPORT.</summary>
        public bool PdfImportRequested { get; private set; }

        /// <summary>True, если выбрана область «окно выбора» (угры запрашивает команда).</summary>
        public bool AreaIsWindow => rbWindowArea != null && rbWindowArea.Checked;

        /// <summary>Отметка checkbox'а типа «Надписи».</summary>
        public bool TextsChecked => chkTexts != null && chkTexts.Checked;

        /// <summary>Отметка checkbox'а типа «Размеры».</summary>
        public bool DimsChecked => chkDims != null && chkDims.Checked;

        /// <summary>Отметка checkbox'а типа «Выноски».</summary>
        public bool LeadersChecked => chkLeaders != null && chkLeaders.Checked;

        /// <summary>Отметка checkbox'а типа «Штриховки».</summary>
        public bool HatchesChecked => chkHatches != null && chkHatches.Checked;

        /// <summary>Отметка checkbox'а типа «Таблицы».</summary>
        public bool TablesChecked => chkTables != null && chkTables.Checked;

        /// <summary>Отметка «использовать встроенное распознавание SHX».</summary>
        public bool UseShxSource => chkShxSource != null && chkShxSource.Checked;

        /// <summary>Отметка «сохранять редакцию до распознавания» (Y/N).</summary>
        public bool SaveRevisionChecked => chkSaveRevision != null && chkSaveRevision.Checked;

        /// <summary>Отметка предобработки «ОЧИСТИТЬ (PURGE)».</summary>
        public bool PurgeRequested => chkPurge != null && chkPurge.Checked;

        /// <summary>Отметка предобработки «ПОВТОР (OVERKILL)».</summary>
        public bool OverkillRequested => chkOverkill != null && chkOverkill.Checked;

        /// <summary>Отметка предобработки «ПОЛРЕД (PEDIT)» (шаг 6).</summary>
        public bool PeditRequested => chkPedit != null && chkPedit.Checked;

        /// <summary>Отметка предобработки «КОНТУР (BOUNDARY)» (шаг 6).</summary>
        public bool BoundaryRequested => chkBoundary != null && chkBoundary.Checked;

        /// <summary>
        /// Конструктор формы настроек.
        /// </summary>
        /// <param name="documentName">Имя активного чертежа (для заголовка).</param>
        /// <param name="counts">Счётчики найденного по типам (ключи: texts,
        /// dims, leaders, hatches, tables) — результат подсчёта ModelSpace.</param>
        /// <param name="shxCommandDisplay">Отображаемое имя встроенной команды
        /// распознавания SHX («уточняется», пока открытый пункт №5 не закрыт).</param>
        public RecognizeSettingsForm(string documentName, Dictionary<string, int> counts,
            string shxCommandDisplay)
        {
            if (counts == null)
                counts = new Dictionary<string, int>();
            string cnt(string key) => counts.TryGetValue(key, out int v) ? v.ToString() : "?";

            // Заголовок с ASCII-маркой TitleMark — опора headless-пробы окна.
            Text = "Настройки распознавания PDF (" + TitleMark + ") — " +
                (string.IsNullOrEmpty(documentName) ? "(без имени)" : documentName);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = true; // видимое top-level окно — условие EnumWindows-пробы
            ClientSize = new Size(560, 504); // сессия 10: +24 px (ряд ПEDIT/BOUNDARY)

            var lblTitle = new Label
            {
                Left = 12,
                Top = 9,
                Width = 536,
                Height = 18,
                Text = "Распознавание PDF — настройка перед распознаванием (шаги 4–6 роадмапа)"
                // Шрифт без Bold: CA1416 (Font — только Windows) при net6.0-windows.
            };
            Controls.Add(lblTitle);

            // --- Группа «Область распознавания» ---
            var grpArea = new GroupBox
            {
                Left = 12,
                Top = 33,
                Width = 536,
                Height = 62,
                Text = "Область распознавания"
            };
            rbAllSpace = new RadioButton
            {
                Left = 14,
                Top = 22,
                Width = 250,
                Height = 22,
                Text = "Весь чертёж (ModelSpace)",
                Checked = true
            };
            rbWindowArea = new RadioButton
            {
                Left = 280,
                Top = 22,
                Width = 250,
                Height = 22,
                Text = "Окно выбора (два угла в командной строке)"
            };
            grpArea.Controls.Add(rbAllSpace);
            grpArea.Controls.Add(rbWindowArea);
            Controls.Add(grpArea);

            // --- Группа «Типы объектов» со счётчиками найденного ---
            var grpTypes = new GroupBox
            {
                Left = 12,
                Top = 101,
                Width = 536,
                Height = 130,
                Text = "Типы объектов — счётчики найдено в ModelSpace"
            };
            chkTexts = new CheckBox
            {
                Left = 14,
                Top = 22,
                Width = 260,
                Height = 22,
                Text = "Надписи (DBText/MText) — найдено: " + cnt("texts"),
                Checked = true
            };
            chkDims = new CheckBox
            {
                Left = 14,
                Top = 47,
                Width = 260,
                Height = 22,
                Text = "Размеры (Dimension) — найдено: " + cnt("dims"),
                Checked = true
            };
            chkLeaders = new CheckBox
            {
                Left = 280,
                Top = 22,
                Width = 250,
                Height = 22,
                Text = "Выноски (Leader) — найдено: " + cnt("leaders"),
                Checked = true
            };
            chkHatches = new CheckBox
            {
                Left = 280,
                Top = 47,
                Width = 250,
                Height = 22,
                Text = "Штриховки (Hatch) — найдено: " + cnt("hatches"),
                Checked = true
            };
            chkTables = new CheckBox
            {
                Left = 280,
                Top = 72,
                Width = 250,
                Height = 22,
                Text = "Таблицы (Table) — найдено: " + cnt("tables"),
                Checked = true
            };
            var lblTypesHint = new Label
            {
                Left = 14,
                Top = 96,
                Width = 516,
                Height = 18,
                Text = "Счётчики — оценка ModelSpace; ядра распознавания: шаг 5 (надписи) + шаг 6 (остальные типы)."
            };
            grpTypes.Controls.Add(chkTexts);
            grpTypes.Controls.Add(chkDims);
            grpTypes.Controls.Add(chkLeaders);
            grpTypes.Controls.Add(chkHatches);
            grpTypes.Controls.Add(chkTables);
            grpTypes.Controls.Add(lblTypesHint);
            Controls.Add(grpTypes);

            // --- Группа «Источник распознавания текста» (SHX, сессия 7) ---
            var grpSource = new GroupBox
            {
                Left = 12,
                Top = 237,
                Width = 536,
                Height = 66,
                Text = "Источник распознавания текста"
            };
            chkShxSource = new CheckBox
            {
                Left = 14,
                Top = 20,
                Width = 516,
                Height = 22,
                Text = "Встроенная «Распознать текст SHX» (ядро шага 5; имя команды — открытый пункт №5)"
            };
            var lblShxCommand = new Label
            {
                Left = 14,
                Top = 44,
                Width = 516,
                Height = 18,
                Text = "Команда встроенного распознавания: " +
                    (string.IsNullOrEmpty(shxCommandDisplay) ? "уточняется" : shxCommandDisplay)
            };
            grpSource.Controls.Add(chkShxSource);
            grpSource.Controls.Add(lblShxCommand);
            Controls.Add(grpSource);

            // --- Группа «Предобработка (опции потока)» (дополнение видения сессии 7;
            // PEDIT/BOUNDARY — шаг 6) ---
            var grpPre = new GroupBox
            {
                Left = 12,
                Top = 309,
                Width = 536,
                Height = 90, // сессия 10: +24 px (второй ряд опций)
                Text = "Предобработка (опции потока распознавания)"
            };
            chkPurge = new CheckBox
            {
                Left = 14,
                Top = 20,
                Width = 250,
                Height = 22,
                Text = "ОЧИСТИТЬ (PURGE)"
            };
            chkOverkill = new CheckBox
            {
                Left = 280,
                Top = 20,
                Width = 250,
                Height = 22,
                Text = "ПОВТОР (OVERKILL)"
            };
            chkPedit = new CheckBox
            {
                Left = 14,
                Top = 44,
                Width = 250,
                Height = 22,
                Text = "ПОЛРЕД (PEDIT)"
            };
            chkBoundary = new CheckBox
            {
                Left = 280,
                Top = 44,
                Width = 250,
                Height = 22,
                Text = "КОНТУР (BOUNDARY)"
            };
            var lblPreHint = new Label
            {
                Left = 14,
                Top = 68,
                Width = 516,
                Height = 18,
                Text = "Встроенные команды ставятся в очередь после распознавания (цепочка: PURGE -> OVERKILL -> PEDIT -> BOUNDARY)."
            };
            grpPre.Controls.Add(chkPurge);
            grpPre.Controls.Add(chkOverkill);
            grpPre.Controls.Add(chkPedit);
            grpPre.Controls.Add(chkBoundary);
            grpPre.Controls.Add(lblPreHint);
            Controls.Add(grpPre);

            // --- Группа «Перед распознаванием» (Y/N сохранение редакции) ---
            var grpSave = new GroupBox
            {
                Left = 12,
                Top = 405, // сессия 10: сдвиг +24 px
                Width = 536,
                Height = 48,
                Text = "Перед распознаванием"
            };
            chkSaveRevision = new CheckBox
            {
                Left = 14,
                Top = 18,
                Width = 516,
                Height = 22,
                Text = "Сохранять редакцию до распознавания (Y/N)",
                Checked = true // Y по умолчанию
            };
            grpSave.Controls.Add(chkSaveRevision);
            Controls.Add(grpSave);

            // --- Кнопки: встроенный импорт / отмена / распознать ---
            btnPdfImport = new Button
            {
                Left = 12,
                Top = 461, // сессия 10: сдвиг +24 px (якорь протоколов: client 12,461)
                Width = 190,
                Height = 30,
                Text = PdfImportButtonMark + " (встроенный импорт)"
            };
            btnPdfImport.Click += (s, e) => { PdfImportRequested = true; Close(); };

            btnCancel = new Button
            {
                Left = 320,
                Top = 461, // сессия 10: сдвиг +24 px (якорь протоколов: client 320,461)
                Width = 100,
                Height = 30,
                Text = CancelButtonText
            };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

            btnRecognize = new Button
            {
                Left = 432,
                Top = 461, // сессия 10: сдвиг +24 px (якорь протоколов: client 432,461)
                Width = 116,
                Height = 30,
                Text = RecognizeButtonText
            };
            btnRecognize.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };

            Controls.Add(btnPdfImport);
            Controls.Add(btnCancel);
            Controls.Add(btnRecognize);

            // Закрытие окна по крестику = DialogResult.Cancel (ShowDialog вернёт Cancel).
            CancelButton = btnCancel;
            AcceptButton = btnRecognize;
        }
    }
}