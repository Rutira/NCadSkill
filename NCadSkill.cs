using HostMgd.ApplicationServices;
using Teigha.Runtime; // IExtensionApplication, CommandMethod (nanoCAD SDK)

namespace NCadSkill
{
    /// <summary>
    /// Основной класс плагина NCadSkill.
    /// Выполняет инициализацию при загрузке в nanoCAD.
    /// </summary>
    public class NCadSkillPlugin : IExtensionApplication
    {
        /// <summary>
        /// Вызывается при загрузке плагина.
        /// </summary>
        public void Initialize()
        {
            Diagnostics.Write("Initialize: плагин загружен, версия " +
                Commands.VersionCommands.GetPluginVersion());
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc != null)
            {
                doc.Editor.WriteMessage("\nNCadSkill загружен успешно!\n");
                doc.Editor.WriteMessage("Версия плагина: {0}\n",
                    Commands.VersionCommands.GetPluginVersion());
                doc.Editor.WriteMessage("Используйте команду NCS_HELLO для проверки.\n");
            }
        }

        /// <summary>
        /// Вызывается при выгрузке плагина.
        /// </summary>
        public void Terminate()
        {
            // Освобождение ресурсов при выгрузке
        }
    }
}