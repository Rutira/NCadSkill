using System;
using System.IO;

namespace NCadSkill
{
    /// <summary>
    /// Журналирование работы плагина в файл — механизм диагностики
    /// для проверки загрузки и команд в nanoCAD.
    /// Файл журнала: %TEMP%\NCadSkill\ncadskill.log
    /// </summary>
    public static class Diagnostics
    {
        private static readonly object Sync = new object();

        /// <summary>Полный путь к файлу журнала.</summary>
        public static string LogFilePath
        {
            get
            {
                var temp = Environment.GetEnvironmentVariable("TEMP");
                if (string.IsNullOrEmpty(temp)) temp = ".";
                var dir = Path.Combine(temp, "NCadSkill");
                return Path.Combine(dir, "ncadskill.log");
            }
        }

        /// <summary>
        /// Добавляет строку времени в журнал. Ошибки записи
        /// глотаются: журналирование не должно ломать команды.
        /// </summary>
        public static void Write(string message)
        {
            try
            {
                var path = LogFilePath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                lock (Sync)
                {
                    File.AppendAllText(
                        path,
                        string.Format("[{0:yyyy-MM-dd HH:mm:ss.fff}] {1}{2}",
                            DateTime.Now, message, Environment.NewLine));
                }
            }
            catch
            {
                // намеренно пусто: диагностика не критична
            }
        }
    }
}