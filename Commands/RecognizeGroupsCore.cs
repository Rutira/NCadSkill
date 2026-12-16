using System;
using System.Collections.Generic;
using System.Globalization;
using HostMgd.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Geometry;

namespace NCadSkill.Commands
{
    /// <summary>
    /// Шаг 7: объединение близких примитивов ModelSpace в именованные блоки.
    /// Каждая группа заменяется отдельно: при сбое её транзакция откатывается,
    /// остальные группы могут быть обработаны независимо.
    /// </summary>
    public static class RecognizeGroupsCore
    {
        public const string CommandName = "NCS_PDF_RECOGNIZE_GROUPS";

        private const int ByLayerColorIndex = 256;
        private const int MaxCellsPerEntity = 100000;
        private const string GroupBlockPrefix = "NCS_GR_";

        private static readonly HashSet<string> PidValveBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NRV", "HV Ball", "AV 45", "AV BF +фланец", "AV 2c", "AV 2 mixproof",
            "HPV", "CV", "Дренаж", "Тройник", "Фильтр", "Переход", "Узкий бачок",
            "PC центробежный", "Гайка", "Смотровое стекло", "Направление"
        };

        public sealed class Options
        {
            public bool ColorControl = true;
            public double GridCell = 100.0;
            public int MinCluster = 2;
            public bool EnterpriseRules = true;
        }

        public sealed class Report
        {
            public int ModelSpaceEntities;
            public int PrimitiveCount;
            public int NcsLayerExcluded;
            public int TablesSkipped;
            public int ProtectedTypesSkipped;
            public int NoExtents;
            public int WideGridEntities;
            public int ClustersFound;
            public int BlocksCreated;
            public int InsertsCreated;
            public int OriginalsErased;
            public int ClusterFailures;
            public readonly List<string> Lines = new List<string>();

            public void Add(string line)
            {
                Lines.Add(line);
            }
        }

        /// <summary>
        /// Сканирует весь *Model_Space; окно выбора намеренно не применяется.
        /// </summary>
        public static Report RunGroupRecognition(Document doc, Options opt)
        {
            var report = new Report();
            if (doc == null)
            {
                report.Add(CommandName + ": нет активного документа");
                return report;
            }

            Database database = doc.Database;
            if (database == null)
            {
                report.Add(CommandName + ": нет базы данных чертежа");
                return report;
            }
            if (opt == null)
                opt = new Options();

            double gridCell = opt.GridCell;
            if (double.IsNaN(gridCell) || double.IsInfinity(gridCell) || gridCell <= 0.0)
            {
                gridCell = 100.0;
                report.Add("группы: некорректная ячейка сетки; использовано значение 100");
            }
            int minCluster = opt.MinCluster < 2 ? 2 : opt.MinCluster;
            if (minCluster != opt.MinCluster)
                report.Add("группы: MinCluster меньше 2; использовано значение 2");

            var entities = new List<Candidate>();
            var layers = new Dictionary<string, LayerInfo>(StringComparer.OrdinalIgnoreCase);
            ObjectId modelSpaceId = ObjectId.Null;

            // Читаем данные слоя один раз и сканируем ModelSpace в ForWrite,
            // поскольку именно этот BTR будет менять транзакция замены.
            try
            {
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    var blockTable = transaction.GetObject(database.BlockTableId, OpenMode.ForRead) as BlockTable;
                    if (blockTable == null)
                    {
                        report.Add(CommandName + ": нет таблицы блоков — распознавание пропущено");
                        transaction.Commit();
                        return report;
                    }

                    var layerTable = transaction.GetObject(database.LayerTableId, OpenMode.ForRead) as LayerTable;
                    if (layerTable != null)
                    {
                        foreach (ObjectId layerId in layerTable)
                        {
                            var layer = transaction.GetObject(layerId, OpenMode.ForRead) as LayerTableRecord;
                            if (layer != null && !layers.ContainsKey(layer.Name))
                                layers.Add(layer.Name, new LayerInfo(layerId, layer.Color.ColorIndex));
                        }
                    }

                    BlockTableRecord? modelSpace = null;
                    foreach (ObjectId blockId in blockTable)
                    {
                        var btr = transaction.GetObject(blockId, OpenMode.ForRead) as BlockTableRecord;
                        if (btr == null || !string.Equals(btr.Name, "*Model_Space", StringComparison.Ordinal))
                            continue;

                        modelSpaceId = blockId;
                        modelSpace = transaction.GetObject(blockId, OpenMode.ForWrite) as BlockTableRecord;
                        break;
                    }
                    if (modelSpace == null)
                    {
                        report.Add(CommandName + ": нет *Model_Space — распознавание пропущено");
                        transaction.Commit();
                        return report;
                    }

                    foreach (ObjectId entityId in modelSpace)
                    {
                        var entity = transaction.GetObject(entityId, OpenMode.ForRead) as Entity;
                        if (entity == null)
                            continue;

                        report.ModelSpaceEntities++;
                        if (entity is Table)
                        {
                            report.TablesSkipped++;
                            continue;
                        }
                        string layerName = entity.Layer ?? string.Empty;
                        if (layerName.StartsWith("NCS_", StringComparison.OrdinalIgnoreCase))
                        {
                            report.NcsLayerExcluded++;
                            continue;
                        }
                        if (IsProtectedAnnotation(entity))
                        {
                            report.ProtectedTypesSkipped++;
                            continue;
                        }

                        string referencedBlockName = string.Empty;
                        var blockReference = entity as BlockReference;
                        if (blockReference != null)
                        {
                            referencedBlockName = GetReferencedBlockName(blockReference, transaction);
                            // Идемпотентность: результаты прошлого запуска не становятся
                            // входными объектами следующего запуска.
                            if (referencedBlockName.StartsWith(GroupBlockPrefix, StringComparison.OrdinalIgnoreCase))
                                continue;
                        }

                        Extents3d extents;
                        try
                        {
                            extents = entity.GeometricExtents;
                        }
                        catch
                        {
                            report.NoExtents++;
                            continue;
                        }

                        Point3d minPoint = extents.MinPoint;
                        Point3d maxPoint = extents.MaxPoint;
                        if (!IsFinite(minPoint.X) || !IsFinite(minPoint.Y) ||
                            !IsFinite(maxPoint.X) || !IsFinite(maxPoint.Y) ||
                            maxPoint.X < minPoint.X || maxPoint.Y < minPoint.Y)
                        {
                            report.NoExtents++;
                            continue;
                        }

                        int rawColor = entity.ColorIndex;
                        int effectiveColor = rawColor;
                        if (rawColor == ByLayerColorIndex)
                        {
                            LayerInfo? layerInfo;
                            if (layers.TryGetValue(layerName, out layerInfo) && layerInfo != null)
                                effectiveColor = layerInfo.ColorIndex;
                        }

                        ObjectId entityLayerId = entity.LayerId;
                        LayerInfo? sourceLayer;
                        if (layers.TryGetValue(layerName, out sourceLayer) && sourceLayer != null)
                            entityLayerId = sourceLayer.Id;

                        var candidate = new Candidate
                        {
                            Id = entityId,
                            LayerName = layerName,
                            LayerId = entityLayerId,
                            EffectiveColor = effectiveColor,
                            MinX = minPoint.X,
                            MinY = minPoint.Y,
                            MaxX = maxPoint.X,
                            MaxY = maxPoint.Y,
                            IsBlockReference = blockReference != null,
                            ReferencedBlockName = referencedBlockName
                        };
                        candidate.MinCellX = CellIndex(candidate.MinX, gridCell);
                        candidate.MinCellY = CellIndex(candidate.MinY, gridCell);
                        candidate.MaxCellX = CellIndex(candidate.MaxX, gridCell);
                        candidate.MaxCellY = CellIndex(candidate.MaxY, gridCell);
                        candidate.IsWide = RequiresWideFallback(candidate);
                        if (candidate.IsWide)
                            report.WideGridEntities++;
                        entities.Add(candidate);
                    }

                    report.PrimitiveCount = entities.Count;
                    transaction.Commit();
                }
            }
            catch (Exception ex)
            {
                report.Add(CommandName + ": ошибка сканирования: " + ex.Message);
                Diagnostics.Write(CommandName + ": ошибка сканирования: " + ex.Message);
                return report;
            }

            List<Cluster> clusters = FindClusters(entities, opt.ColorControl, minCluster);
            report.ClustersFound = clusters.Count;
            var summaries = new List<ClusterSummary>(clusters.Count);
            for (int i = 0; i < clusters.Count; i++)
            {
                ClusterSummary summary = SummarizeCluster(clusters[i], entities, layers, opt.EnterpriseRules);
                summaries.Add(summary);
                if (i < 10)
                {
                    report.Add("группа " + (i + 1).ToString(CultureInfo.InvariantCulture) +
                        ": примитивов=" + clusters[i].Members.Count.ToString(CultureInfo.InvariantCulture) +
                        ", слой=" + summary.TargetLayerName +
                        ", цвет=" + summary.DominantColor.ToString(CultureInfo.InvariantCulture) +
                        ", блок-ссылок=" + summary.BlockReferenceCount.ToString(CultureInfo.InvariantCulture));
                }
                if (summary.UsesPidValveLayer)
                {
                    report.Add("группы: P&ID правило: группа " + (i + 1).ToString(CultureInfo.InvariantCulture) +
                        ", слой вставки=Клапаны, библиотечная ссылка=" + summary.PidBlockName);
                }
            }

            int nextBlockNumber = 1;
            for (int i = 0; i < clusters.Count; i++)
            {
                try
                {
                    ReplaceCluster(database, modelSpaceId, entities, clusters[i], summaries[i],
                        opt.ColorControl, ref nextBlockNumber, report);
                }
                catch (Exception ex)
                {
                    report.ClusterFailures++;
                    report.Add("группы: ошибка замены группы " + (i + 1).ToString(CultureInfo.InvariantCulture) +
                        ": " + ex.Message + " (транзакция группы отменена)");
                    Diagnostics.Write(CommandName + ": ошибка замены группы " + (i + 1) + ": " + ex.Message);
                }
            }

            report.Add("группы: скан *Model_Space: примитивов=" +
                report.PrimitiveCount.ToString(CultureInfo.InvariantCulture) +
                ", исключено на NCS_*-слоях=" + report.NcsLayerExcluded.ToString(CultureInfo.InvariantCulture) +
                ", таблицы пропущены=" + report.TablesSkipped.ToString(CultureInfo.InvariantCulture) +
                ", без габаритов=" + report.NoExtents.ToString(CultureInfo.InvariantCulture) +
                ", всего сущностей=" + report.ModelSpaceEntities.ToString(CultureInfo.InvariantCulture));
            report.Add("группы: кластеров=" + report.ClustersFound.ToString(CultureInfo.InvariantCulture) +
                ", блоков создано=" + report.BlocksCreated.ToString(CultureInfo.InvariantCulture) +
                ", вставок=" + report.InsertsCreated.ToString(CultureInfo.InvariantCulture) +
                ", удалено исходных=" + report.OriginalsErased.ToString(CultureInfo.InvariantCulture) +
                ", контроль цвета=" + (opt.ColorControl ? "да" : "нет") +
                ", ячейка сетки=" + gridCell.ToString("0.###", CultureInfo.InvariantCulture));
            if (report.ProtectedTypesSkipped > 0)
            {
                report.Add("группы: защищенные типы DBText/MText/Dimension/Leader/MLeader пропущены=" +
                    report.ProtectedTypesSkipped.ToString(CultureInfo.InvariantCulture));
            }
            if (report.WideGridEntities > 0)
            {
                report.Add("группы: широких объектов сетки=" + report.WideGridEntities.ToString(CultureInfo.InvariantCulture) +
                    " (использована проверка диапазонов ячеек)");
            }
            if (report.ClusterFailures > 0)
            {
                report.Add("группы: неудачных транзакций кластеров=" + report.ClusterFailures.ToString(CultureInfo.InvariantCulture));
            }
            return report;
        }

        private static bool IsProtectedAnnotation(Entity entity)
        {
            if (entity is DBText || entity is MText || entity is Dimension || entity is Leader)
                return true;

            // Имя типа проверяется без жёсткой ссылки на версию SDK: в разных
            // поставках Teigha класс мультивыноски именуется MLeader/MultiLeader.
            string typeName = entity.GetType().Name;
            return typeName.IndexOf("MLeader", StringComparison.OrdinalIgnoreCase) >= 0 ||
                typeName.IndexOf("MultiLeader", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string GetReferencedBlockName(BlockReference reference, Transaction transaction)
        {
            try
            {
                var definition = transaction.GetObject(reference.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                return definition == null ? string.Empty : (definition.Name ?? string.Empty);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static long CellIndex(double value, double cellSize)
        {
            double index = Math.Floor(value / cellSize);
            if (double.IsNaN(index))
                return 0;
            if (index <= long.MinValue)
                return long.MinValue;
            if (index >= long.MaxValue)
                return long.MaxValue;
            return (long)index;
        }

        private static bool RequiresWideFallback(Candidate candidate)
        {
            double width = (double)candidate.MaxCellX - (double)candidate.MinCellX + 1.0;
            double height = (double)candidate.MaxCellY - (double)candidate.MinCellY + 1.0;
            return width <= 0.0 || height <= 0.0 || width > MaxCellsPerEntity ||
                height > MaxCellsPerEntity || width * height > MaxCellsPerEntity;
        }

        private static List<Cluster> FindClusters(List<Candidate> candidates,
            bool colorControl, int minCluster)
        {
            var unionFind = new UnionFind(candidates.Count);
            var cells = new Dictionary<CellKey, List<int>>();

            for (int i = 0; i < candidates.Count; i++)
            {
                Candidate candidate = candidates[i];
                if (candidate.IsWide)
                    continue;

                for (long x = candidate.MinCellX; ; x++)
                {
                    for (long y = candidate.MinCellY; ; y++)
                    {
                        var key = new CellKey(x, y);
                        if (!cells.TryGetValue(key, out List<int>? occupants) || occupants == null)
                        {
                            occupants = new List<int>();
                            cells.Add(key, occupants);
                        }
                        occupants.Add(i);
                        if (y == candidate.MaxCellY)
                            break;
                    }
                    if (x == candidate.MaxCellX)
                        break;
                }
            }

            // Объекты в одной из 8 соседних ячеек объединяются; если контроль
            // цвета включён, разные эффективные цвета остаются раздельными.
            for (int i = 0; i < candidates.Count; i++)
            {
                Candidate candidate = candidates[i];
                if (candidate.IsWide)
                    continue;

                for (long x = candidate.MinCellX; ; x++)
                {
                    for (long y = candidate.MinCellY; ; y++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            long neighborX;
                            if (!TryOffset(x, dx, out neighborX))
                                continue;
                            for (int dy = -1; dy <= 1; dy++)
                            {
                                long neighborY;
                                if (!TryOffset(y, dy, out neighborY))
                                    continue;
                                if (!cells.TryGetValue(new CellKey(neighborX, neighborY), out List<int>? occupants) || occupants == null)
                                    continue;

                                for (int n = 0; n < occupants.Count; n++)
                                {
                                    int otherIndex = occupants[n];
                                    if (otherIndex <= i)
                                        continue;
                                    if (colorControl && candidate.EffectiveColor != candidates[otherIndex].EffectiveColor)
                                        continue;
                                    unionFind.Union(i, otherIndex);
                                }
                            }
                        }
                        if (y == candidate.MaxCellY)
                            break;
                    }
                    if (x == candidate.MaxCellX)
                        break;
                }
            }

            // Очень большие extents не размножаем на сотни тысяч ключей: для
            // пар с такими объектами сравниваем диапазоны floor(extents/cell).
            for (int i = 0; i < candidates.Count; i++)
            {
                for (int j = i + 1; j < candidates.Count; j++)
                {
                    Candidate left = candidates[i];
                    Candidate right = candidates[j];
                    if (!left.IsWide && !right.IsWide)
                        continue;
                    if (colorControl && left.EffectiveColor != right.EffectiveColor)
                        continue;
                    if (CellRangesAreAdjacent(left, right))
                        unionFind.Union(i, j);
                }
            }

            var byRoot = new Dictionary<int, Cluster>();
            for (int i = 0; i < candidates.Count; i++)
            {
                int root = unionFind.Find(i);
                if (!byRoot.TryGetValue(root, out Cluster? cluster) || cluster == null)
                {
                    cluster = new Cluster();
                    byRoot[root] = cluster;
                }
                cluster.Members.Add(i);
            }

            var clusters = new List<Cluster>();
            // Кандидаты обходятся в ModelSpace порядке, поэтому номер группы
            // и имена блоков стабильны для одного и того же чертежа.
            var seenRoots = new HashSet<int>();
            for (int i = 0; i < candidates.Count; i++)
            {
                int root = unionFind.Find(i);
                if (!seenRoots.Add(root))
                    continue;
                Cluster cluster = byRoot[root];
                if (cluster.Members.Count >= minCluster)
                    clusters.Add(cluster);
            }
            return clusters;
        }

        private static bool TryOffset(long value, int offset, out long result)
        {
            if (offset < 0 && value == long.MinValue || offset > 0 && value == long.MaxValue)
            {
                result = value;
                return false;
            }
            result = value + offset;
            return true;
        }

        private static bool CellRangesAreAdjacent(Candidate left, Candidate right)
        {
            return RangesTouchOrNeighbor(left.MinCellX, left.MaxCellX, right.MinCellX, right.MaxCellX) &&
                RangesTouchOrNeighbor(left.MinCellY, left.MaxCellY, right.MinCellY, right.MaxCellY);
        }

        private static bool RangesTouchOrNeighbor(long firstMin, long firstMax, long secondMin, long secondMax)
        {
            if (firstMax < secondMin && IsMoreThanOneCellApart(firstMax, secondMin))
                return false;
            if (secondMax < firstMin && IsMoreThanOneCellApart(secondMax, firstMin))
                return false;
            return true;
        }

        private static bool IsMoreThanOneCellApart(long lower, long upper)
        {
            // lower < upper гарантирует, что upper - 1 не переполняется.
            return lower < upper && lower < upper - 1;
        }

        private static ClusterSummary SummarizeCluster(Cluster cluster, List<Candidate> candidates,
            Dictionary<string, LayerInfo> layers, bool enterpriseRules)
        {
            var layerCounts = new Dictionary<string, LayerTally>(StringComparer.OrdinalIgnoreCase);
            var colorCounts = new Dictionary<int, int>();
            int blockReferences = 0;
            string pidBlockName = string.Empty;

            foreach (int memberIndex in cluster.Members)
            {
                Candidate candidate = candidates[memberIndex];
                if (!layerCounts.TryGetValue(candidate.LayerName, out LayerTally? tally) || tally == null)
                {
                    tally = new LayerTally(candidate.LayerName, candidate.LayerId);
                    layerCounts[candidate.LayerName] = tally;
                }
                tally.Count++;

                int colorCount;
                colorCounts.TryGetValue(candidate.EffectiveColor, out colorCount);
                colorCounts[candidate.EffectiveColor] = colorCount + 1;

                if (candidate.IsBlockReference)
                {
                    blockReferences++;
                    if (enterpriseRules && pidBlockName.Length == 0 && PidValveBlocks.Contains(candidate.ReferencedBlockName))
                        pidBlockName = candidate.ReferencedBlockName;
                }
            }

            LayerTally? dominantLayer = null;
            foreach (LayerTally tally in layerCounts.Values)
            {
                if (dominantLayer == null || tally.Count > dominantLayer.Count ||
                    (tally.Count == dominantLayer.Count && CompareLayerNames(tally.Name, dominantLayer.Name) < 0))
                    dominantLayer = tally;
            }

            int dominantColor = ByLayerColorIndex;
            int dominantColorCount = -1;
            foreach (KeyValuePair<int, int> pair in colorCounts)
            {
                if (pair.Value > dominantColorCount ||
                    (pair.Value == dominantColorCount && pair.Key < dominantColor))
                {
                    dominantColor = pair.Key;
                    dominantColorCount = pair.Value;
                }
            }

            string targetLayerName = dominantLayer == null ? string.Empty : dominantLayer.Name;
            ObjectId targetLayerId = dominantLayer == null ? ObjectId.Null : dominantLayer.Id;
            bool usePidLayer = enterpriseRules && pidBlockName.Length > 0;
            if (usePidLayer)
            {
                if (layers.TryGetValue("Клапаны", out LayerInfo? valveLayer) && valveLayer != null)
                {
                    targetLayerName = "Клапаны";
                    targetLayerId = valveLayer.Id;
                }
                else
                {
                    usePidLayer = false;
                }
            }

            return new ClusterSummary
            {
                TargetLayerName = targetLayerName,
                TargetLayerId = targetLayerId,
                DominantColor = dominantColor,
                BlockReferenceCount = blockReferences,
                UsesPidValveLayer = usePidLayer,
                PidBlockName = pidBlockName
            };
        }

        private static int CompareLayerNames(string left, string right)
        {
            int insensitive = string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
            return insensitive != 0 ? insensitive : string.Compare(left, right, StringComparison.Ordinal);
        }

        private static void ReplaceCluster(Database database, ObjectId modelSpaceId, List<Candidate> candidates,
            Cluster cluster, ClusterSummary summary, bool colorControl, ref int nextBlockNumber, Report report)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var blockTable = transaction.GetObject(database.BlockTableId, OpenMode.ForWrite) as BlockTable;
                if (blockTable == null)
                    throw new InvalidOperationException("нет таблицы блоков");

                if (summary.TargetLayerId.IsNull)
                    throw new InvalidOperationException("не найден слой вставки " + summary.TargetLayerName);
                var targetLayer = transaction.GetObject(summary.TargetLayerId, OpenMode.ForRead) as LayerTableRecord;
                if (targetLayer == null)
                    throw new InvalidOperationException("слой вставки недоступен: " + summary.TargetLayerName);

                string blockName;
                do
                {
                    blockName = GroupBlockPrefix + nextBlockNumber.ToString(CultureInfo.InvariantCulture);
                    nextBlockNumber++;
                }
                while (BlockNameExists(blockTable, transaction, blockName));

                var definition = new BlockTableRecord { Name = blockName };
                ObjectId definitionId = blockTable.Add(definition);
                transaction.AddNewlyCreatedDBObject(definition, true);

                var sourceIds = new ObjectIdCollection();
                foreach (int memberIndex in cluster.Members)
                    sourceIds.Add(candidates[memberIndex].Id);

                var idMap = new IdMapping();
                database.DeepCloneObjects(sourceIds, definitionId, idMap, false);

                // Не удаляем ни одного оригинала, пока не подтверждено наличие
                // клона для каждого участника группы.
                foreach (int memberIndex in cluster.Members)
                {
                    ObjectId sourceId = candidates[memberIndex].Id;
                    ObjectId cloneId = ObjectId.Null;
                    try
                    {
                        var pair = idMap.Lookup(sourceId);
                        cloneId = pair.Value;
                    }
                    catch
                    {
                        // Ниже это считается неполным клонированием и откатывает группу.
                    }
                    if (cloneId.IsNull)
                        throw new InvalidOperationException("DeepCloneObjects не вернул клон для " + sourceId.Handle);
                }

                var modelSpace = transaction.GetObject(modelSpaceId, OpenMode.ForWrite) as BlockTableRecord;
                if (modelSpace == null)
                    throw new InvalidOperationException("*Model_Space недоступен для записи");

                var insert = new BlockReference(Point3d.Origin, definitionId)
                {
                    LayerId = summary.TargetLayerId,
                    ColorIndex = colorControl && IsAciColor(summary.DominantColor)
                        ? summary.DominantColor
                        : ByLayerColorIndex
                };
                modelSpace.AppendEntity(insert);
                transaction.AddNewlyCreatedDBObject(insert, true);

                foreach (int memberIndex in cluster.Members)
                {
                    var source = transaction.GetObject(candidates[memberIndex].Id, OpenMode.ForWrite) as Entity;
                    if (source == null)
                        throw new InvalidOperationException("исходный объект недоступен для удаления");
                    source.Erase();
                }

                transaction.Commit();
                report.BlocksCreated++;
                report.InsertsCreated++;
                report.OriginalsErased += cluster.Members.Count;
            }
        }

        private static bool IsAciColor(int colorIndex)
        {
            return colorIndex >= 1 && colorIndex <= 255;
        }

        private static bool BlockNameExists(BlockTable blockTable, Transaction transaction, string name)
        {
            foreach (ObjectId blockId in blockTable)
            {
                var record = transaction.GetObject(blockId, OpenMode.ForRead) as BlockTableRecord;
                if (record != null && string.Equals(record.Name, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private sealed class Candidate
        {
            public ObjectId Id;
            public string LayerName = string.Empty;
            public ObjectId LayerId;
            public int EffectiveColor;
            public double MinX;
            public double MinY;
            public double MaxX;
            public double MaxY;
            public long MinCellX;
            public long MinCellY;
            public long MaxCellX;
            public long MaxCellY;
            public bool IsWide;
            public bool IsBlockReference;
            public string ReferencedBlockName = string.Empty;
        }

        private sealed class LayerInfo
        {
            public readonly ObjectId Id;
            public readonly int ColorIndex;

            public LayerInfo(ObjectId id, int colorIndex)
            {
                Id = id;
                ColorIndex = colorIndex;
            }
        }

        private sealed class LayerTally
        {
            public readonly string Name;
            public readonly ObjectId Id;
            public int Count;

            public LayerTally(string name, ObjectId id)
            {
                Name = name;
                Id = id;
            }
        }

        private sealed class Cluster
        {
            public readonly List<int> Members = new List<int>();
        }

        private sealed class ClusterSummary
        {
            public string TargetLayerName = string.Empty;
            public ObjectId TargetLayerId;
            public int DominantColor;
            public int BlockReferenceCount;
            public bool UsesPidValveLayer;
            public string PidBlockName = string.Empty;
        }

        private struct CellKey : IEquatable<CellKey>
        {
            public readonly long X;
            public readonly long Y;

            public CellKey(long x, long y)
            {
                X = x;
                Y = y;
            }

            public bool Equals(CellKey other)
            {
                return X == other.X && Y == other.Y;
            }

            public override bool Equals(object? obj)
            {
                return obj is CellKey && Equals((CellKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (int)(X ^ (X >> 32));
                    return (hash * 397) ^ (int)(Y ^ (Y >> 32));
                }
            }
        }

        private sealed class UnionFind
        {
            private readonly int[] _parents;
            private readonly byte[] _ranks;

            public UnionFind(int count)
            {
                _parents = new int[count];
                _ranks = new byte[count];
                for (int i = 0; i < count; i++)
                    _parents[i] = i;
            }

            public int Find(int value)
            {
                int root = value;
                while (_parents[root] != root)
                    root = _parents[root];
                while (_parents[value] != value)
                {
                    int next = _parents[value];
                    _parents[value] = root;
                    value = next;
                }
                return root;
            }

            public void Union(int left, int right)
            {
                int leftRoot = Find(left);
                int rightRoot = Find(right);
                if (leftRoot == rightRoot)
                    return;
                if (_ranks[leftRoot] < _ranks[rightRoot])
                    _parents[leftRoot] = rightRoot;
                else if (_ranks[leftRoot] > _ranks[rightRoot])
                    _parents[rightRoot] = leftRoot;
                else
                {
                    _parents[rightRoot] = leftRoot;
                    _ranks[leftRoot]++;
                }
            }
        }
    }
}
