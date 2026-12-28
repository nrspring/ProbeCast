using Microsoft.Data.Sqlite;

namespace ProbeCast.Data;

internal sealed class CookStore(string databasePath)
{
    public const int MaxTitleLength = 120;
    private const string PollIntervalColumn = "poll_interval_seconds INTEGER NOT NULL DEFAULT 5 CHECK(poll_interval_seconds IN (5, 10, 20, 30, 60))";

    public string DatabasePath { get; } = Path.GetFullPath(databasePath);

    public void Initialize(bool create = true)
    {
        if (File.Exists(DatabasePath))
        {
            using var existing = Open(SqliteOpenMode.ReadOnly);
            using var schema = existing.CreateCommand();
            schema.CommandText = """
                SELECT count(*) FROM sqlite_schema
                WHERE type = 'table' AND name IN ('cooks', 'probe_samples');
                """;
            if ((long)schema.ExecuteScalar()! != 2)
                throw new InvalidDataException("The selected file is not a ProbeCast or Cook Monitor database.");
        }
        else if (!create)
        {
            throw new FileNotFoundException("Select the database again if it was moved or renamed.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $$"""
            CREATE TABLE IF NOT EXISTS cooks (
                id INTEGER PRIMARY KEY,
                title TEXT NOT NULL CHECK(length(trim(title)) BETWEEN 1 AND 120),
                started_at_ms INTEGER NOT NULL,
                ended_at_ms INTEGER CHECK(ended_at_ms >= started_at_ms)
            );
            CREATE TABLE IF NOT EXISTS probe_samples (
                cook_id INTEGER NOT NULL REFERENCES cooks(id),
                probe_address TEXT NOT NULL,
                observed_at_ms INTEGER NOT NULL,
                probe_name TEXT NOT NULL,
                food_c REAL,
                ambient_c REAL,
                tip_1_c REAL,
                tip_2_c REAL,
                tip_3_c REAL,
                tip_4_c REAL,
                battery_percent INTEGER,
                electronics_c REAL,
                rssi_dbm INTEGER NOT NULL,
                {{PollIntervalColumn}},
                PRIMARY KEY(cook_id, observed_at_ms, probe_address)
            ) WITHOUT ROWID;
            """;
        command.ExecuteNonQuery();

        command.CommandText = """
            SELECT EXISTS (
                SELECT 1 FROM pragma_table_info('probe_samples') WHERE name = 'poll_interval_seconds'
            );
            """;
        if ((long)command.ExecuteScalar()! == 0)
        {
            command.CommandText = $"ALTER TABLE probe_samples ADD COLUMN {PollIntervalColumn};";
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public Cook StartCook(string title)
    {
        title = title.Trim();
        if (title.Length is < 1 or > MaxTitleLength)
            throw new ArgumentException("Enter a cook title with 1 to 120 characters.", nameof(title));

        var started = DateTimeOffset.UtcNow;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO cooks (title, started_at_ms) VALUES ($title, $started) RETURNING id;
            """;
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$started", started.ToUnixTimeMilliseconds());
        return new Cook((long)command.ExecuteScalar()!, title, started, null);
    }

    public Cook EndCook(Cook cook)
    {
        var ended = DateTimeOffset.UtcNow;
        if (ended < cook.StartedAt)
            ended = cook.StartedAt;

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE cooks SET ended_at_ms = $ended WHERE id = $id;";
        command.Parameters.AddWithValue("$ended", ended.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$id", cook.Id);
        command.ExecuteNonQuery();
        return cook with { EndedAt = ended };
    }

    public void SaveSamples(long cookId, IReadOnlyList<ProbeSample> samples)
    {
        if (samples.Count == 0)
            return;

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO probe_samples (
                cook_id, probe_address, observed_at_ms, probe_name, food_c, ambient_c,
                tip_1_c, tip_2_c, tip_3_c, tip_4_c, battery_percent, electronics_c, rssi_dbm,
                poll_interval_seconds
            ) VALUES (
                $cook, $address, $time, $name, $food, $ambient,
                $tip1, $tip2, $tip3, $tip4, $battery, $electronics, $rssi, $interval
            ) ON CONFLICT(cook_id, observed_at_ms, probe_address) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$cook", cookId);
        var address = command.Parameters.Add("$address", SqliteType.Text);
        var time = command.Parameters.Add("$time", SqliteType.Integer);
        var name = command.Parameters.Add("$name", SqliteType.Text);
        var food = command.Parameters.Add("$food", SqliteType.Real);
        var ambient = command.Parameters.Add("$ambient", SqliteType.Real);
        var tip1 = command.Parameters.Add("$tip1", SqliteType.Real);
        var tip2 = command.Parameters.Add("$tip2", SqliteType.Real);
        var tip3 = command.Parameters.Add("$tip3", SqliteType.Real);
        var tip4 = command.Parameters.Add("$tip4", SqliteType.Real);
        var battery = command.Parameters.Add("$battery", SqliteType.Integer);
        var electronics = command.Parameters.Add("$electronics", SqliteType.Real);
        var rssi = command.Parameters.Add("$rssi", SqliteType.Integer);
        var interval = command.Parameters.Add("$interval", SqliteType.Integer);

        foreach (var sample in samples)
        {
            address.Value = sample.Address;
            time.Value = sample.Timestamp.ToUnixTimeMilliseconds();
            name.Value = sample.ProbeName;
            food.Value = DatabaseValue(sample.Temperatures.Food);
            ambient.Value = DatabaseValue(sample.Temperatures.Ambient);
            tip1.Value = DatabaseValue(sample.Temperatures.Tip1);
            tip2.Value = DatabaseValue(sample.Temperatures.Tip2);
            tip3.Value = DatabaseValue(sample.Temperatures.Tip3);
            tip4.Value = DatabaseValue(sample.Temperatures.Tip4);
            battery.Value = DatabaseValue(sample.Battery);
            electronics.Value = DatabaseValue(sample.ElectronicsCelsius);
            rssi.Value = sample.Rssi;
            interval.Value = sample.PollIntervalSeconds;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public void DeleteCook(long cookId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM probe_samples WHERE cook_id = $cook;
            DELETE FROM cooks WHERE id = $cook;
            """;
        command.Parameters.AddWithValue("$cook", cookId);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public IReadOnlyList<Cook> GetCooks()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, title, started_at_ms, ended_at_ms FROM cooks ORDER BY started_at_ms DESC, id DESC;";
        using var reader = command.ExecuteReader();
        var cooks = new List<Cook>();
        while (reader.Read())
        {
            cooks.Add(new Cook(reader.GetInt64(0), reader.GetString(1), ReadTime(reader, 2),
                reader.IsDBNull(3) ? null : ReadTime(reader, 3)));
        }

        return cooks;
    }

    public IReadOnlyList<ProbeSample> GetSamples(long cookId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT probe_address, probe_name, observed_at_ms, food_c, ambient_c, tip_1_c, tip_2_c,
                tip_3_c, tip_4_c, battery_percent, electronics_c, rssi_dbm, poll_interval_seconds
            FROM probe_samples WHERE cook_id = $cook ORDER BY observed_at_ms, probe_address;
            """;
        command.Parameters.AddWithValue("$cook", cookId);
        using var reader = command.ExecuteReader();
        var samples = new List<ProbeSample>();
        while (reader.Read())
        {
            var temperatures = new ProbeTemperatures(ReadDouble(reader, 3), ReadDouble(reader, 4),
                ReadDouble(reader, 5), ReadDouble(reader, 6), ReadDouble(reader, 7), ReadDouble(reader, 8));
            samples.Add(new ProbeSample(reader.GetString(0), reader.GetString(1), ReadTime(reader, 2),
                temperatures, reader.IsDBNull(9) ? null : reader.GetInt32(9), ReadDouble(reader, 10),
                reader.GetInt16(11), reader.GetInt32(12)));
        }

        return samples;
    }

    private SqliteConnection Open(SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = mode,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 3
        }.ToString());

        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static object DatabaseValue<T>(T? value) where T : struct =>
        value is { } reading ? reading : DBNull.Value;

    private static DateTimeOffset ReadTime(SqliteDataReader reader, int column) =>
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(column));

    private static double? ReadDouble(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetDouble(column);
}
