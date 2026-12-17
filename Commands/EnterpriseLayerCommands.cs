using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HostMgd.ApplicationServices;
using Teigha.Colors;
using Teigha.DatabaseServices;
using Teigha.Runtime;
using Application = HostMgd.ApplicationServices.Application;

namespace NCadSkill.Commands
{
    /// <summary>
    /// Применяет проверенный манифест стандартных слоёв предприятия.
    /// Отсутствующие определения создаются; существующие только сверяются.
    /// </summary>
    public static class EnterpriseLayerCommands
    {
        public const string CommandName = "NCS_ENTERPRISE_LAYERS";
        private const string ManifestResourceName = "NCadSkill.enterprise-layers.json";
        private const double NumericTolerance = 0.000001;
        private static readonly JsonSerializerOptions JsonOptions =
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        [CommandMethod(CommandName)]
        public static void ApplyEnterpriseLayers()
        {
            Diagnostics.Write(CommandName + ": вызов");
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null)
            {
                Diagnostics.Write(CommandName + ": нет активного документа/базы данных");
                return;
            }

            try
            {
                EnterpriseManifest manifest = LoadManifest();
                ValidateManifest(manifest);
                ApplyManifest(doc.Database, manifest, out List<string> details,
                    out int createdLayers, out int matchedLayers, out int mismatchedLayers,
                    out int skippedLayers, out int createdLinetypes, out int matchedLinetypes,
                    out int mismatchedLinetypes);

                foreach (string detail in details)
                {
                    Diagnostics.Write(CommandName + ": " + detail);
                    doc.Editor.WriteMessage("\n" + detail);
                }
                foreach (KeyValuePair<string, string> mapping in manifest.Mappings)
                    Diagnostics.Write(CommandName + ": mapping " + mapping.Key + " -> " + mapping.Value);

                string summary = "создано слоёв=" + createdLayers +
                    ", совпало=" + matchedLayers + ", конфликтов слоёв=" + mismatchedLayers +
                    ", пропусков reserved=" + skippedLayers +
                    ", создано типов линий=" + createdLinetypes +
                    ", совпало типов линий=" + matchedLinetypes +
                    ", конфликтов типов линий=" + mismatchedLinetypes;
                Diagnostics.Write(CommandName + ": OK; schemaVersion=" + manifest.SchemaVersion + "; " + summary);
                doc.Editor.WriteMessage("\n" + CommandName + ": OK; " + summary + "\n");
            }
            catch (System.Exception ex)
            {
                Diagnostics.Write(CommandName + ": ERROR: " + ex);
                doc.Editor.WriteMessage("\n" + CommandName + ": ошибка: " + ex.Message + "\n");
            }
        }

        private static EnterpriseManifest LoadManifest()
        {
            Assembly assembly = typeof(EnterpriseLayerCommands).Assembly;
            using (Stream? stream = assembly.GetManifestResourceStream(ManifestResourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException("Не найден ресурс манифеста: " + ManifestResourceName);
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    EnterpriseManifest? manifest = JsonSerializer.Deserialize<EnterpriseManifest>(
                        reader.ReadToEnd(), JsonOptions);
                    if (manifest == null) throw new InvalidDataException("Манифест JSON пуст или некорректен.");
                    return manifest;
                }
            }
        }

        private static void ValidateManifest(EnterpriseManifest manifest)
        {
            if (manifest.SchemaVersion != 1)
                throw new InvalidDataException("Неподдерживаемая schemaVersion: " + manifest.SchemaVersion);
            if (manifest.Layers == null || manifest.Linetypes == null || manifest.Mappings == null)
                throw new InvalidDataException("Манифест должен содержать layers, linetypes и mappings.");

            var layerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var linetypeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LinetypeDefinition definition in manifest.Linetypes)
            {
                if (definition == null || string.IsNullOrWhiteSpace(definition.Name) ||
                    !linetypeNames.Add(definition.Name))
                    throw new InvalidDataException("Пустое/повторное имя типа линии в манифесте.");
                if (definition.Pattern == null || definition.Pattern.Length == 0 ||
                    definition.PatternLength <= 0)
                    throw new InvalidDataException("У типа линии " + definition.Name + " нет dash-pattern.");
                double total = 0;
                foreach (double dash in definition.Pattern)
                {
                    if (double.IsNaN(dash) || double.IsInfinity(dash) || Math.Abs(dash) <= NumericTolerance)
                        throw new InvalidDataException("Недопустимое значение dash-pattern: " + definition.Name);
                    total += Math.Abs(dash);
                }
                if (Math.Abs(total - definition.PatternLength) > NumericTolerance)
                    throw new InvalidDataException("PatternLength не совпадает с pattern: " + definition.Name);
            }

            foreach (LayerDefinition definition in manifest.Layers)
            {
                if (definition == null || string.IsNullOrWhiteSpace(definition.Name) ||
                    !layerNames.Add(definition.Name))
                    throw new InvalidDataException("Пустое/повторное имя слоя в манифесте.");
                if (definition.Aci < 1 || definition.Aci > 255)
                    throw new InvalidDataException("Недопустимый ACI у слоя " + definition.Name);
                if (string.IsNullOrWhiteSpace(definition.Linetype))
                    throw new InvalidDataException("Не задан linetype для слоя " + definition.Name);
                if (!string.Equals(definition.Linetype, "Continuous", StringComparison.OrdinalIgnoreCase) &&
                    !linetypeNames.Contains(definition.Linetype))
                    throw new InvalidDataException("Тип линии не описан в манифесте: " + definition.Linetype);
            }
            foreach (KeyValuePair<string, string> mapping in manifest.Mappings)
            {
                if (!layerNames.Contains(mapping.Value))
                    throw new InvalidDataException("Mapping " + mapping.Key + " ссылается на неизвестный слой " + mapping.Value);
            }
        }

        private static void ApplyManifest(Database database, EnterpriseManifest manifest,
            out List<string> details, out int createdLayers, out int matchedLayers,
            out int mismatchedLayers, out int skippedLayers, out int createdLinetypes,
            out int matchedLinetypes, out int mismatchedLinetypes)
        {
            details = new List<string>();
            createdLayers = matchedLayers = mismatchedLayers = skippedLayers = 0;
            createdLinetypes = matchedLinetypes = mismatchedLinetypes = 0;
            var invalidLinetypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var linetypeTable = transaction.GetObject(database.LinetypeTableId, OpenMode.ForWrite) as LinetypeTable;
                var layerTable = transaction.GetObject(database.LayerTableId, OpenMode.ForWrite) as LayerTable;
                if (linetypeTable == null || layerTable == null)
                    throw new InvalidOperationException("Не удалось открыть таблицу слоёв или типов линий.");

                foreach (LinetypeDefinition definition in manifest.Linetypes)
                {
                    ObjectId id = FindLinetypeId(linetypeTable, transaction, definition.Name);
                    if (!id.IsNull)
                    {
                        var existing = transaction.GetObject(id, OpenMode.ForRead) as LinetypeTableRecord;
                        if (existing != null && LinetypeMatches(existing, definition))
                        {
                            matchedLinetypes++;
                            details.Add("LINETYPE OK: " + definition.Name);
                        }
                        else
                        {
                            mismatchedLinetypes++;
                            invalidLinetypes.Add(definition.Name);
                            details.Add("LINETYPE MISMATCH (не перезаписан): " + definition.Name);
                        }
                        continue;
                    }

                    var record = new LinetypeTableRecord
                    {
                        Name = definition.Name,
                        PatternLength = definition.PatternLength,
                        NumDashes = definition.Pattern.Length
                    };
                    for (int i = 0; i < definition.Pattern.Length; i++)
                        record.SetDashLengthAt(i, definition.Pattern[i]);
                    ObjectId createdId = linetypeTable.Add(record);
                    transaction.AddNewlyCreatedDBObject(record, true);
                    if (createdId.IsNull) throw new InvalidOperationException("Не удалось создать тип линии " + definition.Name);
                    createdLinetypes++;
                    details.Add("LINETYPE CREATED: " + definition.Name);
                }

                foreach (LayerDefinition definition in manifest.Layers)
                {
                    ObjectId layerId = FindLayerId(layerTable, transaction, definition.Name);
                    if (layerId.IsNull && !definition.Managed)
                    {
                        skippedLayers++;
                        details.Add("RESERVED SKIP: " + definition.Name + " (не создаётся)");
                        continue;
                    }

                    ObjectId linetypeId = FindLinetypeId(linetypeTable, transaction, definition.Linetype);
                    if (linetypeId.IsNull || invalidLinetypes.Contains(definition.Linetype))
                    {
                        mismatchedLayers++;
                        details.Add("LAYER SKIP: " + definition.Name + " (тип линии недоступен/конфликтует: " + definition.Linetype + ")");
                        continue;
                    }

                    if (layerId.IsNull)
                    {
                        var record = new LayerTableRecord
                        {
                            Name = definition.Name,
                            Color = Color.FromColorIndex(ColorMethod.ByAci, (short)definition.Aci),
                            LinetypeObjectId = linetypeId,
                            LineWeight = (LineWeight)definition.Lineweight,
                            IsPlottable = definition.Plottable
                        };
                        ObjectId createdId = layerTable.Add(record);
                        transaction.AddNewlyCreatedDBObject(record, true);
                        if (createdId.IsNull) throw new InvalidOperationException("Не удалось создать слой " + definition.Name);
                        createdLayers++;
                        details.Add("LAYER CREATED: " + definition.Name + " ACI=" + definition.Aci + " linetype=" + definition.Linetype);
                        continue;
                    }

                    var existingLayer = transaction.GetObject(layerId, OpenMode.ForRead) as LayerTableRecord;
                    if (existingLayer != null && LayerMatches(existingLayer, definition, linetypeId, transaction))
                    {
                        matchedLayers++;
                        details.Add("LAYER OK: " + definition.Name);
                    }
                    else
                    {
                        mismatchedLayers++;
                        details.Add("LAYER MISMATCH (не перезаписан): " + definition.Name);
                    }
                }

                transaction.Commit();
            }
        }

        private static bool LinetypeMatches(LinetypeTableRecord record, LinetypeDefinition definition)
        {
            if (record.NumDashes != definition.Pattern.Length ||
                Math.Abs(record.PatternLength - definition.PatternLength) > NumericTolerance)
                return false;
            for (int i = 0; i < definition.Pattern.Length; i++)
                if (Math.Abs(record.DashLengthAt(i) - definition.Pattern[i]) > NumericTolerance)
                    return false;
            return true;
        }

        private static bool LayerMatches(LayerTableRecord record, LayerDefinition definition,
            ObjectId linetypeId, Transaction transaction)
        {
            var currentLinetype = transaction.GetObject(record.LinetypeObjectId, OpenMode.ForRead) as LinetypeTableRecord;
            return currentLinetype != null &&
                record.Color.ColorIndex == definition.Aci &&
                string.Equals(currentLinetype.Name, definition.Linetype, StringComparison.OrdinalIgnoreCase) &&
                (int)record.LineWeight == definition.Lineweight &&
                record.IsPlottable == definition.Plottable &&
                record.LinetypeObjectId == linetypeId;
        }

        private static ObjectId FindLayerId(LayerTable table, Transaction transaction, string name)
        {
            foreach (ObjectId id in table)
            {
                var record = transaction.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                if (record != null && string.Equals(record.Name, name, StringComparison.OrdinalIgnoreCase))
                    return id;
            }
            return ObjectId.Null;
        }

        private static ObjectId FindLinetypeId(LinetypeTable table, Transaction transaction, string name)
        {
            foreach (ObjectId id in table)
            {
                var record = transaction.GetObject(id, OpenMode.ForRead) as LinetypeTableRecord;
                if (record != null && string.Equals(record.Name, name, StringComparison.OrdinalIgnoreCase))
                    return id;
            }
            return ObjectId.Null;
        }

        private sealed class EnterpriseManifest
        {
            public int SchemaVersion { get; set; }
            public string SourceDwg { get; set; } = string.Empty;
            public string DerivedDwg { get; set; } = string.Empty;
            public string SourceSha256 { get; set; } = string.Empty;
            public string DerivedSha256 { get; set; } = string.Empty;
            public List<LinetypeDefinition> Linetypes { get; set; } = new List<LinetypeDefinition>();
            public List<LayerDefinition> Layers { get; set; } = new List<LayerDefinition>();
            public Dictionary<string, string> Mappings { get; set; } = new Dictionary<string, string>();
        }

        private sealed class LinetypeDefinition
        {
            public string Name { get; set; } = string.Empty;
            public double PatternLength { get; set; }
            public double[] Pattern { get; set; } = Array.Empty<double>();
        }

        private sealed class LayerDefinition
        {
            public string Name { get; set; } = string.Empty;
            public int Aci { get; set; }
            public string Linetype { get; set; } = string.Empty;
            public int Lineweight { get; set; }
            public bool Plottable { get; set; }
            public bool Managed { get; set; }
        }
    }
}
