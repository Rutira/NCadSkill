using System.Reflection;
using HostMgd.ApplicationServices;
using Teigha.Runtime;

namespace NCadSkill.Commands
{
    /// <summary>
    /// Вывод версии плагина NCadSkill.
    /// Запуск: NCS_VERSION
    /// </summary>
    public static class VersionCommands
    {
        /// <summary>Имя команды nanoCAD.</summary>
        public const string CommandName = "NCS_VERSION";

        /// <summary>
        /// Возвращает версию сборки плагина (major.minor.build)
        /// из атрибутов AssemblyInfo.cs.
        /// </summary>
        public static string GetPluginVersion()
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version == null ? "неизвестна" : version.ToString(3);
        }

        /// <summary>
        /// Печатает версию плагина в командную строку nanoCAD.
        /// </summary>
        [CommandMethod(CommandName)]
        public static void PrintVersion()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            doc.Editor.WriteMessage(
                "\nNCadSkill: версия плагина {0}\n",
                GetPluginVersion());
        }
    }
}