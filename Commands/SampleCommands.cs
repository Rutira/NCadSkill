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
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            var editor = doc.Editor;
            editor.WriteMessage("\nДобро пожаловать в NCadSkill!\n");

            MessageBox.Show(
                "Добро пожаловать в NCadSkill!",
                "NCadSkill",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        /// <summary>
        /// Команда проверки текущего чертежа.
        /// Запуск: NCS_INFO
        /// </summary>
        [CommandMethod("NCS_INFO")]
        public static void GetDrawingInfo()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            var editor = doc.Editor;
            var db = doc.Database;
            if (db == null) return;

            editor.WriteMessage("\n--- Информация о чертеже ---");
            editor.WriteMessage("\nИмя файла: " + db.Filename);
            editor.WriteMessage("\nВерсия: " + db.OriginalFileVersion);
            editor.WriteMessage("\n----------------------------\n");
        }
    }
}