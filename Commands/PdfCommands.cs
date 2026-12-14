using System;
using System.Text;
using HostMgd.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Runtime; // CommandMethod (nanoCAD SDK)
using Application = HostMgd.ApplicationServices.Application; // разрешение конфликтов

namespace NCadSkill.Commands
{
    /// <summary>
    /// Диагностика подложек (в том числе PDF) текущего чертежа.
    /// Запуск: NCS_PDF_INFO
    /// </summary>
    public static class PdfCommands
    {
        /// <summary>Имя команды nanoCAD.</summary>
        public const string CommandName = "NCS_PDF_INFO";

        /// <summary>
        /// Печатает в командную строку и журнал Diagnostics сведения обо всех
        /// подложках чертежа (PdfReference и прочие UnderlayReference):
        /// файл-источник, лист, положение, размеры, видимость и свойства
        /// определения подложки (PdfDefinition.ActiveFileName и пр.).
        /// Нулевой риск: только чтение, без изменения чертежа.
        /// </summary>
        [CommandMethod(CommandName)]
        public static void PdfInfo()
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

            int totalCount = 0; // все подложки любого типа
            int pdfCount = 0;   // из них PDF
            var report = new StringBuilder();

            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var blockTable = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                    if (blockTable != null)
                    {
                        // Перебираем все пространства (ModelSpace и все Layouts).
                        foreach (ObjectId btId in blockTable)
                        {
                            var btr = tr.GetObject(btId, OpenMode.ForRead) as BlockTableRecord;
                            if (btr == null) continue;

                            foreach (ObjectId entId in btr)
                            {
                                var ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                                if (ent == null) continue;
                                var ur = ent as UnderlayReference;
                                if (ur == null) continue;

                                totalCount++;
                                bool isPdf = ent is PdfReference;
                                if (isPdf) pdfCount++;

                                report.AppendLine(string.Format(
                                    "[{0}] Пространство: {1}, тип: {2}",
                                    totalCount, btr.Name, ent.GetType().Name));
                                report.AppendLine("  Файл подложки: " + ur.Path);
                                report.AppendLine("  Лист: " + ur.NameOfSheet);
                                report.AppendLine(string.Format(
                                    "  Позиция: ({0:0.##}, {1:0.##}, {2:0.##}), размеры: {3:0.##} x {4:0.##}, поворот: {5:0.##} град.",
                                    ur.Position.X, ur.Position.Y, ur.Position.Z,
                                    ur.Width, ur.Height, ur.Rotation * 180.0 / Math.PI));
                                report.AppendLine(string.Format(
                                    "  Отображается: {0}, обрезана: {1}, монохром: {2}",
                                    ur.IsOn ? "да" : "нет",
                                    ur.IsClipped ? "да" : "нет",
                                    ur.Monochrome ? "да" : "нет"));

                                // Свойства определения подложки (PdfDefinition и пр.).
                                if (!ur.DefinitionId.IsNull)
                                {
                                    var def = tr.GetObject(ur.DefinitionId, OpenMode.ForRead) as UnderlayDefinition;
                                    if (def != null)
                                    {
                                        report.AppendLine(string.Format(
                                            "  Определение ({0}): ActiveFileName={1}, SourceFileName={2}, загружена={3}, элемент={4}",
                                            def.GetType().Name, def.ActiveFileName, def.SourceFileName,
                                            def.Loaded ? "да" : "нет", def.ItemName));
                                    }
                                }
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex) // полное имя: Teigha.Runtime.Exception конфликтует с System.Exception
            {
                Diagnostics.Write(CommandName + ": ОШИБКА: " + ex.Message);
                doc.Editor.WriteMessage("\n{0}: ошибка — {1}\n", CommandName, ex.Message);
                return;
            }

            doc.Editor.WriteMessage("\n--- {0}: подложки чертежа ---\n", CommandName);
            if (totalCount == 0)
            {
                doc.Editor.WriteMessage("Подложки не найдены (в том числе PDF: 0).\n");
            }
            else
            {
                doc.Editor.WriteMessage("\n{0}", report.ToString());
                doc.Editor.WriteMessage("\nВсего подложек: {0}, из них PDF: {1}.\n",
                    totalCount, pdfCount);
            }
            doc.Editor.WriteMessage("----------------------------------------\n");

            Diagnostics.Write(CommandName + ": OK, всего подложек=" + totalCount +
                ", PDF=" + pdfCount +
                (totalCount > 0 ? "; детали:\n" + report.ToString() : ""));
        }
    }
}
