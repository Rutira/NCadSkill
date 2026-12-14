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
            Diagnostics.Write(CommandName + ": вызов");
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                Diagnostics.Write(CommandName + ": нет активного документа");
                return;
            }

            var version = GetPluginVersion();
            doc.Editor.WriteMessage(
                "\nNCadSkill: версия плагина {0}\n",
                version);
            Diagnostics.Write(CommandName + ": OK, версия " + version);
        }
    }
}