using Microsoft.Data.Sqlite;
using VisionForge.Contracts;
using VisionForge.Models;
using VisionForge.Vision;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace VisionForge.Services;

/// <summary>
/// 检测历史库（SQLite）。按检测方案分表存储：每个方案一张
/// <c>inspection_records_{Key}</c> 表，公共列共享，方案特有列由
/// <see cref="ProcessorColumn"/> 声明并展开为真实 SQL 列。
/// 这样不同方案的结果互不污染，且每个字段都是可筛选/排序/统计的独立列，
/// 而非塞进一个 JSON 字符串。
/// </summary>
public sealed class InspectionHistoryService
{
    private readonly string connectionString;
    private readonly object databaseLock = new();

    // 各方案表结构：Key -> 该方案的特有列（公共列统一处理，不在此列出）
    private readonly Dictionary<string, IReadOnlyList<ProcessorColumn>> processorSchemas = new();

    // 公共列；处理器 Key 已由分表表名确定，不重复存储。
    private static readonly string[] CommonColumns =
    {
        "inspected_at", "batch_number", "product_model", "operator_name",
        "recipe_name", "recipe_version", "plc_cycle_id", "result", "judgement_code",
        "judgement_reason", "processing_time_ms", "ng_image_path"
    };

    // 公共列中文表头（与 CommonColumns 一一对应），用于 CSV
    private static readonly string[] CommonHeaders =
    {
        "检测方案", "检测时间", "批次", "产品型号", "操作员", "配方名称", "配方版本",
        "PLC周期", "结果", "判定代码", "判定原因", "耗时ms", "NG图片"
    };

    public InspectionHistoryService(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        string fullPath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Pooling = false
        }.ToString();
    }

    /// <summary>登记某检测方案的表结构（键与特有列）。应在 Initialize 前调用。</summary>
    public void RegisterProcessor(string key, IReadOnlyList<ProcessorColumn> columns)
    {
        if (processorSchemas.TryGetValue(key, out IReadOnlyList<ProcessorColumn>? previous))
        {
            foreach (ProcessorColumn oldColumn in previous)
            {
                ProcessorColumn? current = columns.FirstOrDefault(x => x.Name == oldColumn.Name);
                if (current is null || current.Type != oldColumn.Type)
                    throw new InvalidOperationException($"处理器 {key} 的 Schema 删除或改变了列 {oldColumn.Name}；请显式迁移旧表后再启用。");
            }
            processorSchemas[key] = columns;
            return;
        }
        ProcessorContractValidator.Validate(key, key, columns, [], processorSchemas.Keys);
        processorSchemas[key] = columns ?? Array.Empty<ProcessorColumn>();
    }

    public void Initialize()
    {
        lock (databaseLock)
        {
            using SqliteConnection connection = OpenConnection();
            foreach (var (key, columns) in processorSchemas)
                CreateOrUpdateTable(connection, key, columns);
        }
    }

    private static void CreateOrUpdateTable(SqliteConnection connection, string key, IReadOnlyList<ProcessorColumn> columns)
    {
        string tableName = TableName(key);
        var sb = new StringBuilder();
        sb.Append($"CREATE TABLE IF NOT EXISTS {Quote(tableName)} ({Quote("id")} INTEGER PRIMARY KEY AUTOINCREMENT, ");
        foreach (string col in CommonColumns)
        {
            string def = col switch
            {
                "inspected_at" or "batch_number" or "result" or "judgement_code" or "judgement_reason"
                    => "TEXT NOT NULL",
                "product_model" => "TEXT NOT NULL DEFAULT 'DEFAULT'",
                "operator_name" => "TEXT NOT NULL DEFAULT '未填写'",
                "recipe_name" => "TEXT NOT NULL DEFAULT '默认配方'",
                "recipe_version" => "TEXT NOT NULL DEFAULT '1.0'",
                "plc_cycle_id" or "ng_image_path" => "TEXT NULL",
                "processing_time_ms" => "REAL NOT NULL",
                _ => "TEXT NULL"
            };
            sb.Append($"{Quote(col)} {def}, ");
        }
        foreach (ProcessorColumn col in columns)
            sb.Append($"{Quote(col.Name)} {SqlType(col.Type)} NULL, ");
        sb.Length -= 2; // 去掉末尾 ", "
        sb.Append(");");
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sb.ToString();
        command.ExecuteNonQuery();

        using SqliteCommand index = connection.CreateCommand();
        index.CommandText = $"CREATE INDEX IF NOT EXISTS {Quote("idx_" + key + "_time")} ON {Quote(tableName)}({Quote("inspected_at")} DESC);";
        index.ExecuteNonQuery();

        Dictionary<string, string> actual = ReadColumns(connection, tableName);
        if (actual.ContainsKey("processor_key"))
        {
            // 旧版分表遗留的冗余列。表名已唯一确定处理器 Key，删除该列不会丢失业务数据。
            using SqliteCommand drop = connection.CreateCommand();
            drop.CommandText = $"ALTER TABLE {Quote(tableName)} DROP COLUMN {Quote("processor_key")};";
            drop.ExecuteNonQuery();
            actual = ReadColumns(connection, tableName);
        }
        var expectedNames = new HashSet<string>(CommonColumns.Concat(columns.Select(x => x.Name)), StringComparer.OrdinalIgnoreCase)
        {
            "id"
        };
        foreach (string existing in actual.Keys)
        {
            if (!expectedNames.Contains(existing))
                throw new InvalidOperationException($"处理器 {key} 的历史表包含已删除或改名的列 {existing}；请显式迁移旧表后再启用该插件。");
        }
        foreach (ProcessorColumn column in columns)
        {
            string expected = SqlType(column.Type);
            if (actual.TryGetValue(column.Name, out string? current))
            {
                if (!string.Equals(current, expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"处理器 {key} 的历史列 {column.Name} 类型已由 {current} 变为 {expected}；请显式迁移旧表后再启用该插件。");
                continue;
            }
            using SqliteCommand alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE {Quote(tableName)} ADD COLUMN {Quote(column.Name)} {expected} NULL;";
            alter.ExecuteNonQuery();
        }
    }

    public long Save(string processorKey, InspectionRecord record)
    {
        if (!processorSchemas.TryGetValue(processorKey, out var extraColumns))
            throw new InvalidOperationException($"未注册的检测方案：{processorKey}");
        ValidateExtraValues(processorKey, extraColumns, record.ExtraValues);
        lock (databaseLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            var allColumns = CommonColumns.Concat(extraColumns.Select(c => c.Name)).ToArray();
            var placeholders = allColumns.Select(c => "$" + c).ToArray();
            command.CommandText = $@"
                INSERT INTO {Quote(TableName(processorKey))}
                ({string.Join(", ", allColumns.Select(Quote))})
                VALUES ({string.Join(", ", placeholders)});
                SELECT last_insert_rowid();";
            AddCommonParameters(command, record);
            foreach (ProcessorColumn col in extraColumns)
            {
                object? value = record.ExtraValues != null && record.ExtraValues.TryGetValue(col.Name, out var v)
                    ? v : null;
                command.Parameters.AddWithValue("$" + col.Name, value ?? DBNull.Value);
            }
            return (long)(command.ExecuteScalar() ?? 0L);
        }
    }

    public IReadOnlyList<InspectionRecord> Query(
        string? processorKey = null,
        string? resultFilter = null,
        string? batch = null,
        string? productModel = null,
        int limit = 500,
        DateTimeOffset? from = null,
        DateTimeOffset? toExclusive = null)
    {
        if (limit is < 1 or > 5000) throw new ArgumentOutOfRangeException(nameof(limit));
        var records = new List<InspectionRecord>();
        // 按时间倒序合并多个方案表的结果
        var keys = processorKey is null
            ? processorSchemas.Keys.ToList()
            : new List<string> { processorKey };

        lock (databaseLock)
        {
            using SqliteConnection connection = OpenConnection();
            foreach (string key in keys)
            {
                if (!processorSchemas.ContainsKey(key)) continue;
                records.AddRange(QuerySingleTable(connection, key, resultFilter, batch, productModel, limit, from, toExclusive));
            }
        }
        records.Sort((a, b) => b.InspectedAt.CompareTo(a.InspectedAt));
        return records.Count <= limit ? records : records.GetRange(0, limit);
    }

    private List<InspectionRecord> QuerySingleTable(
        SqliteConnection connection, string key,
        string? resultFilter, string? batch, string? productModel,
        int limit, DateTimeOffset? from, DateTimeOffset? toExclusive)
    {
        var extraColumns = processorSchemas[key];
        var allColumns = CommonColumns.Concat(extraColumns.Select(c => c.Name)).ToArray();
        var conditions = new List<string>();
        using SqliteCommand command = connection.CreateCommand();
        if (resultFilter is "OK" or "NG")
        {
            conditions.Add("result = $result");
            command.Parameters.AddWithValue("$result", resultFilter);
        }
        if (!string.IsNullOrWhiteSpace(batch))
        {
            conditions.Add("batch_number = $batch");
            command.Parameters.AddWithValue("$batch", batch!.Trim());
        }
        if (!string.IsNullOrWhiteSpace(productModel))
        {
            conditions.Add("product_model = $product");
            command.Parameters.AddWithValue("$product", productModel!.Trim());
        }
        if (from.HasValue)
        {
            conditions.Add("inspected_at >= $from");
            command.Parameters.AddWithValue("$from", from.Value.ToUniversalTime().ToString("O"));
        }
        if (toExclusive.HasValue)
        {
            conditions.Add("inspected_at < $to");
            command.Parameters.AddWithValue("$to", toExclusive.Value.ToUniversalTime().ToString("O"));
        }
        string where = conditions.Count == 0 ? string.Empty : "WHERE " + string.Join(" AND ", conditions);
        command.CommandText = $@"
            SELECT id, {string.Join(", ", allColumns)}
            FROM {Quote(TableName(key))} {where}
            ORDER BY {Quote("inspected_at")} DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", limit);

        using SqliteDataReader reader = command.ExecuteReader();
        var result = new List<InspectionRecord>();
        while (reader.Read())
        {
            var extra = new Dictionary<string, object?>();
            // SELECT 首列是 id，随后才是 allColumns，因此 allColumns[i] 落在 reader 的第 (i + 1) 列。
            // 之前直接用 i 取值会漏掉 id 的偏移，导致方案特有列整体读串一位（CSV/网格错乱的根因）。
            for (int i = CommonColumns.Length; i < allColumns.Length; i++)
            {
                string name = allColumns[i];
                int col = i + 1;
                extra[name] = reader.IsDBNull(col) ? null : reader.GetValue(col);
            }
            result.Add(ReadCommon(reader, key, extra.Count == 0 ? null : extra));
        }
        return result;
    }

    public InspectionStatistics GetSummary()
    {
        lock (databaseLock)
        {
            using SqliteConnection connection = OpenConnection();
            int total = 0, ok = 0, ng = 0;
            foreach (string key in processorSchemas.Keys)
            {
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = $@"
                    SELECT COUNT(*),
                           COALESCE(SUM(CASE WHEN result='OK' THEN 1 ELSE 0 END),0),
                           COALESCE(SUM(CASE WHEN result='NG' THEN 1 ELSE 0 END),0)
                    FROM {Quote(TableName(key))};";
                using SqliteDataReader reader = command.ExecuteReader();
                if (reader.Read())
                {
                    total += reader.GetInt32(0);
                    ok += reader.GetInt32(1);
                    ng += reader.GetInt32(2);
                }
            }
            return new InspectionStatistics(total, ok, ng, new Dictionary<string, int>());
        }
    }

    public IReadOnlyList<string> GetReferencedNgImagePaths()
    {
        lock (databaseLock)
        {
            var paths = new List<string>();
            using SqliteConnection connection = OpenConnection();
            foreach (string key in processorSchemas.Keys)
            {
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = $@"
                    SELECT DISTINCT ng_image_path
                    FROM {Quote(TableName(key))}
                    WHERE ng_image_path IS NOT NULL AND TRIM(ng_image_path) <> '';";
                using SqliteDataReader reader = command.ExecuteReader();
                while (reader.Read()) paths.Add(reader.GetString(0));
            }
            return paths;
        }
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private static void AddCommonParameters(SqliteCommand command, InspectionRecord record)
    {
        command.Parameters.AddWithValue("$inspected_at", record.InspectedAt.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$batch_number", record.BatchNumber);
        command.Parameters.AddWithValue("$product_model", record.ProductModel);
        command.Parameters.AddWithValue("$operator_name", record.OperatorName);
        command.Parameters.AddWithValue("$recipe_name", record.RecipeName);
        command.Parameters.AddWithValue("$recipe_version", record.RecipeVersion);
        command.Parameters.AddWithValue("$plc_cycle_id", (object?)record.PlcCycleId ?? DBNull.Value);
        command.Parameters.AddWithValue("$result", record.Result);
        command.Parameters.AddWithValue("$judgement_code", record.JudgementCode);
        command.Parameters.AddWithValue("$judgement_reason", record.JudgementReason);
        command.Parameters.AddWithValue("$processing_time_ms", record.ProcessingTimeMs);
        command.Parameters.AddWithValue("$ng_image_path", (object?)record.NgImagePath ?? DBNull.Value);
    }

    private static InspectionRecord ReadCommon(SqliteDataReader reader, string processorKey, IReadOnlyDictionary<string, object?>? extra)
    {
        return new InspectionRecord
        {
            Id = reader.GetInt64(0),
            ProcessorKey = processorKey,
            InspectedAt = DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
            BatchNumber = reader.GetString(2),
            ProductModel = reader.GetString(3),
            OperatorName = reader.GetString(4),
            RecipeName = reader.GetString(5),
            RecipeVersion = reader.GetString(6),
            PlcCycleId = reader.IsDBNull(7) ? null : reader.GetString(7),
            Result = reader.GetString(8),
            JudgementCode = reader.GetString(9),
            JudgementReason = reader.GetString(10),
            ProcessingTimeMs = reader.GetDouble(11),
            NgImagePath = reader.IsDBNull(12) ? null : reader.GetString(12),
            ExtraValues = extra
        };
    }

    /// <summary>CSV 导出辅助：返回公共列表头（供导出服务拼接方案特有列头）。</summary>
    public static IReadOnlyList<string> CommonCsvHeaders => CommonHeaders;

    private static string TableName(string key) => "inspection_records_" + key;

    private static string Quote(string identifier) => '"' + identifier.Replace("\"", "\"\"") + '"';

    private static Dictionary<string, string> ReadColumns(SqliteConnection connection, string tableName)
    {
        var columns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using SqliteCommand info = connection.CreateCommand();
        info.CommandText = $"PRAGMA table_info({Quote(tableName)});";
        using SqliteDataReader reader = info.ExecuteReader();
        while (reader.Read()) columns[reader.GetString(1)] = reader.GetString(2);
        return columns;
    }

    private static void ValidateExtraValues(string processorKey, IReadOnlyList<ProcessorColumn> schema, IReadOnlyDictionary<string, object?>? values)
    {
        var expected = schema.ToDictionary(x => x.Name, StringComparer.Ordinal);
        foreach (var (name, value) in values ?? new Dictionary<string, object?>())
        {
            if (!expected.TryGetValue(name, out ProcessorColumn? column))
                throw new InvalidOperationException($"处理器 {processorKey} 返回了未声明的结果字段：{name}");
            bool valid = value is null || column.Type switch
            {
                ProcessorColumnType.Text => value is string,
                ProcessorColumnType.Real => value is double or float or decimal,
                ProcessorColumnType.Integer => value is int or long or short or byte,
                _ => false
            };
            if (!valid) throw new InvalidOperationException($"处理器 {processorKey} 的结果字段 {name} 类型与 Schema 不一致。");
        }
    }

    public void UnregisterProcessor(string key) => processorSchemas.Remove(key);

    private static string SqlType(ProcessorColumnType type) => type switch
    {
        ProcessorColumnType.Text => "TEXT",
        ProcessorColumnType.Real => "REAL",
        ProcessorColumnType.Integer => "INTEGER",
        _ => "TEXT"
    };
}
