using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace NCadSkill.Forms
{
    /// <summary>
    /// Модальная форма настроек распознавания PDF (роадмап
    /// pdf-recognition-plan, шаги 4+6+7): выбор области распознавания, checkbox'ы
    /// типов объектов со счётчиками найденного, источник распознавания SHX
    /// (открытый пункт №5 — имя команды уточняется; контрол отключён
    /// Enabled=false до реализации), Y/N-сохранение редакции до распознавания,
    /// кнопка вызова встроенного импорта PDFIMPORT («Файл -&gt; Импорт PDF...»)
    /// и опции предобработки PURGE/OVERKILL (шаг 5) + PEDIT/BOUNDARY (шаг 6).
    /// Форма «глупая»: только сбор настроек; журналирование и действия —
    /// на стороне команды (Commands/PdfRecognizeCommands.cs).
    /// Раскладка шага 7: 560x479; новая группа блоков/групп, существующие
    /// «Перед распознаванием» и кнопки сдвинуты вниз на 52 px.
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
        private readonly CheckBox chkGroups;
        private readonly CheckBox chkColorControl;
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

        /// <summary>Запрос пользователя на распознавание блоков/групп (шаг 7).</summary>
        public bool GroupsRequested => chkGroups != null && chkGroups.Checked;

        /// <summary>Ограничивать кластеры одним эффективным цветом (правило P&amp;ID).</summary>
        public bool ColorControlRequested => chkColorControl != null && chkColorControl.Checked;

        /// <summary>
        /// Конструктор формы настроек.
        /// </summary>
        /// <param name="documentName">Имя активного чертежа; в заголовок НЕ
        /// выводится (полный путь не помещается в габарит окна — правка
        /// владельца сессии 12), параметр сохранён для совместимости вызовов.</param>
        /// <param name="counts">Счётчики найденного по типам (ключи: texts,
        /// dims, leaders, hatches, tables) — результат подсчёта ModelSpace.</param>
        /// <param name="shxCommandDisplay">Отображаемое имя встроенной команды
        /// распознавания SHX; на форме НЕ выводится (избыточная подпись убрана
        /// по правке владельца сессии 12), параметр сохранён для совместимости.</param>
        public RecognizeSettingsForm(string documentName, Dictionary<string, int> counts,
            string shxCommandDisplay)
        {
            if (counts == null)
                counts = new Dictionary<string, int>();
            string cnt(string key) => counts.TryGetValue(key, out int v) ? v.ToString() : "?";

            // Заголовок с ASCII-маркой TitleMark — опора headless-пробы окна;
            // путь документа из заголовка убран (не помещался — красная пометка
            // «1» владельца, сессия 12).
            Text = "Настройки распознавания PDF (" + TitleMark + ")";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = true; // видимое top-level окно — условие EnumWindows-пробы
            ClientSize = new Size(560, 479); // шаг 7: место для новой группы блоков/групп

            var lblTitle = new Label
            {
                Left = 12,
                Top = 9,
                Width = 536,
                Height = 18,
                Text = "Распознавание PDF"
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
                // Короткий текст: полный «(два угла в командной строке)» не
                // помещался в 250 px (красная пометка «1», сессия 12).
                Text = "Окно выбора (два угла)"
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
                Height = 100,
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
            grpTypes.Controls.Add(chkTexts);
            grpTypes.Controls.Add(chkDims);
            grpTypes.Controls.Add(chkLeaders);
            grpTypes.Controls.Add(chkHatches);
            grpTypes.Controls.Add(chkTables);
            Controls.Add(grpTypes);

            // --- Группа «Источник распознавания текста» (SHX, сессия 7) ---
            // Функция не реализована (открытый пункт №5 — имя команды):
            // контрол отключён Enabled=false (правка владельца сессии 12);
            // избыточные пояснительные подписи убраны с формы.
            var grpSource = new GroupBox
            {
                Left = 12,
                Top = 207,
                Width = 536,
                Height = 44,
                Text = "Источник распознавания текста"
            };
            chkShxSource = new CheckBox
            {
                Left = 14,
                Top = 16,
                Width = 516,
                Height = 22,
                Text = "Распознать текст SHX",
                Enabled = false
            };
            grpSource.Controls.Add(chkShxSource);
            Controls.Add(grpSource);

            // --- Группа «Предобработка (опции потока)» (дополнение видения сессии 7;
            // PEDIT/BOUNDARY — шаг 6) ---
            var grpPre = new GroupBox
            {
                Left = 12,
                Top = 257,
                Width = 536,
                Height = 70,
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
            grpPre.Controls.Add(chkPurge);
            grpPre.Controls.Add(chkOverkill);
            grpPre.Controls.Add(chkPedit);
            grpPre.Controls.Add(chkBoundary);
            Controls.Add(grpPre);

            // --- Группа «Блоки/группы» (шаг 7) ---
            var grpGroups = new GroupBox
            {
                Left = 12,
                Top = 333,
                Width = 536,
                Height = 48,
                Text = "Блоки/группы (шаг 7)"
            };
            chkGroups = new CheckBox
            {
                Left = 14,
                Top = 17,
                Width = 260,
                Height = 22,
                Text = "Определять блоки/группы (Y/N)"
            };
            chkColorControl = new CheckBox
            {
                Left = 280,
                Top = 17,
                Width = 250,
                Height = 22,
                Text = "Контроль цвета (один цвет, P&ID)",
                Checked = true
            };
            grpGroups.Controls.Add(chkGroups);
            grpGroups.Controls.Add(chkColorControl);
            Controls.Add(grpGroups);

            // --- Группа «Перед распознаванием» (Y/N сохранение редакции) ---
            var grpSave = new GroupBox
            {
                Left = 12,
                Top = 385,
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
            // Текст кнопки импорта = только ASCII-марка (пояснение
            // «(встроенный импорт)» убрано: не помещалось/избыточно — правка
            // владельца сессии 12).
            btnPdfImport = new Button
            {
                Left = 12,
                Top = 441, // шаг 7: якорь протокола client 12,441
                Width = 190,
                Height = 30,
                Text = PdfImportButtonMark
            };
            btnPdfImport.Click += (s, e) => { PdfImportRequested = true; Close(); };

            btnCancel = new Button
            {
                Left = 320,
                Top = 441, // шаг 7: якорь протокола client 320,441
                Width = 100,
                Height = 30,
                Text = CancelButtonText
            };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

            btnRecognize = new Button
            {
                Left = 432,
                Top = 441, // шаг 7: якорь протокола client 432,441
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