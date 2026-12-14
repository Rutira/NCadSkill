using System.Windows.Forms;
using HostMgd.ApplicationServices;
using HostMgd.EditorInput;
using Teigha.Runtime; // CommandMethod (nanoCAD SDK)
using Application = HostMgd.ApplicationServices.Application; // разрешение конфликтов с System.Windows.Forms

namespace NCadSkill.Commands
{
    /// <summary>
    /// Пример команды для nanoCAD.
    /// </summary>
    public static class SampleCommands
    {
        /// <summary>
        /// Приветственная команда.
        /// Запуск: NCS_HELLO
        /// </summary>
        [CommandMethod("NCS_HELLO")]
        public static void Hello()
        {
            Diagnostics.Write("NCS_HELLO: вызов");
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                Diagnostics.Write("NCS_HELLO: нет активного документа");
                return;
            }

            var editor = doc.Editor;
            editor.WriteMessage("\nДобро пожаловать в NCadSkill!\n");
            Diagnostics.Write("NCS_HELLO: сообщение в командную строку выведено, показ MessageBox");

            MessageBox.Show(
                "Добро пожаловать в NCadSkill!",
                "NCadSkill",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            Diagnostics.Write("NCS_HELLO: MessageBox закрыт пользователем");
        }

        /// <summary>
        /// Команда проверки текущего чертежа.
        /// Запуск: NCS_INFO
        /// </summary>
        [CommandMethod("NCS_INFO")]
        public static void GetDrawingInfo()
        {
            Diagnostics.Write("NCS_INFO: вызов");
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                Diagnostics.Write("NCS_INFO: нет активного документа");
                return;
            }

            var editor = doc.Editor;
            var db = doc.Database;
            if (db == null)
            {
                Diagnostics.Write("NCS_INFO: нет базы данных чертежа");
                return;
            }

            editor.WriteMessage("\n--- Информация о чертеже ---");
            editor.WriteMessage("\nИмя файла: " + db.Filename);
            editor.WriteMessage("\nВерсия: " + db.OriginalFileVersion);
            editor.WriteMessage("\n----------------------------\n");
            Diagnostics.Write("NCS_INFO: OK, файл=" + db.Filename +
                ", версия=" + db.OriginalFileVersion);
        }
    }
}