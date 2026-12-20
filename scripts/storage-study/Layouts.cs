using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Apache.Arrow;
using DuckDB.NET.Data;
using Microsoft.Data.Sqlite;
using Parquet;
using Parquet.Schema;

interface IRow<T> where T : unmanaged
{
    long Time { get; }
    long Published { get; }
    static abstract int Fields { get; }
    void Split(Span<long> values);
    static abstract T Join(ReadOnlySpan<long> values);
}

readonly partial record struct Tick : IRow<Tick>
{
    public static int Fields => 12;
    public void Split(Span<long> v)
    {
        v[0] = Time; v[1] = Record; v[2] = Received; v[3] = Price; v[4] = Published;
        v[5] = EndTime; v[6] = EndReceived; v[7] = Sequence; v[8] = Size;
        v[9] = EndSequence; v[10] = Side; v[11] = Quality;
    }
    public static Tick Join(ReadOnlySpan<long> v) => new(v[0], v[1], v[2], v[3], v[4], v[5],
        v[6], (uint)v[7], (uint)v[8], (uint)v[9], (byte)v[10], (byte)v[11]);
}

readonly partial record struct Candle : IRow<Candle>
{
    public static int Fields => 8;
    public long Published => 0; // final historical projection only
    public void Split(Span<long> v)
    {
        v[0] = Time; v[1] = Open; v[2] = High; v[3] = Low; v[4] = Close;
        v[5] = Volume; v[6] = Correction; v[7] = State;
    }
    public static Candle Join(ReadOnlySpan<long> v) => new(v[0], v[1], v[2], v[3], v[4],
        v[5], v[6], (byte)v[7]);
}

readonly record struct Window(long From, long To, long Cursor = long.MaxValue)
{
    public static Window All => new(long.MinValue, long.MaxValue);
    public bool Contains<T>(in T row) where T : unmanaged, IRow<T> =>
        row.Time >= From && row.Time < To && row.Published <= Cursor;
}

static class Layout<T> where T : unmanaged, IRow<T>
{
    public const int Block = 4096, Group = 16384;
    static readonly string[] Names = Enumerable.Range(0, T.Fields).Select(i => $"v{i}").ToArray();

    public static void Write(string kind, string path, T[] rows)
    {
        switch (kind)
        {
            case "bin": WriteBinary(path, rows); break;
            case "sql": WriteSql(path, rows); break;
            case "pq": WriteParquet(path, rows).GetAwaiter().GetResult(); break;
            default: throw new ArgumentException(kind);
        }
    }

    public static void Read(string kind, string path, Window window, ReadOnlySpanAction<T, Window> emit)
    {
        switch (kind)
        {
            case "bin": ReadBinary(path, window, emit); break;
            case "sql": ReadSql(path, window, emit); break;
            case "pq": ReadParquet(path, window, emit).GetAwaiter().GetResult(); break;
            case "duck": ReadArrow(path, window, emit); break;
            default: throw new ArgumentException(kind);
        }
    }

    // Only for this little-endian trial. Block offsets are implicit. Never bisect on exchange time.
    static void WriteBinary(string path, T[] rows)
    {
        using var output = File.Create(path);
        using var writer = new BinaryWriter(output);
        writer.Write(rows.Length);
        for (int i = 0; i < rows.Length; i += Block)
        {
            long min = long.MaxValue, max = long.MinValue;
            foreach (ref readonly var row in rows.AsSpan(i, Math.Min(Block, rows.Length - i)))
            {
                min = Math.Min(min, row.Time);
                max = Math.Max(max, row.Time);
            }
            writer.Write(min);
            writer.Write(max);
        }
        output.Write(MemoryMarshal.AsBytes(rows.AsSpan()));
    }

    static void ReadBinary(string path, Window w, ReadOnlySpanAction<T, Window> emit)
    {
        using var input = File.OpenRead(path);
        using var reader = new BinaryReader(input);
        int count = reader.ReadInt32();
        var index = new long[((count + Block - 1) / Block) * 2];
        input.ReadExactly(MemoryMarshal.AsBytes(index.AsSpan()));
        var buffer = new T[Math.Min(count, Block)];
        for (int i = 0; i < count; i += Block)
        {
            var span = buffer.AsSpan(0, Math.Min(Block, count - i));
            var bytes = MemoryMarshal.AsBytes(span);
            int k = i / Block * 2;
            if (index[k] >= w.To || index[k + 1] < w.From) input.Position += bytes.Length;
            else
            {
                input.ReadExactly(bytes);
                emit(span, w);
            }
        }
    }

    static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = mode, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    static void WriteSql(string path, T[] rows)
    {
        using var db = Open(path, SqliteOpenMode.ReadWriteCreate);
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        int key = typeof(T) == typeof(Tick) ? 1 : 0;
        var fields = Names.Select((name, i) => name + (i == key ? " INTEGER PRIMARY KEY" : " INTEGER NOT NULL"));
        command.CommandText = $"CREATE TABLE data ({string.Join(',', fields)})";
        command.ExecuteNonQuery();
        command.CommandText = $"INSERT INTO data VALUES ({string.Join(',', Names.Select(x => "$" + x))})";
        var args = Names.Select(n => command.Parameters.Add("$" + n, SqliteType.Integer)).ToArray();
        command.Prepare();
        Span<long> values = stackalloc long[T.Fields];
        foreach (ref readonly var row in rows.AsSpan())
        {
            row.Split(values);
            for (int j = 0; j < args.Length; j++) args[j].Value = values[j];
            command.ExecuteNonQuery();
        }
        if (key == 1)
        {
            command.Parameters.Clear();
            command.CommandText = "CREATE INDEX by_time ON data(v0)";
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    static string Filter(Window w) => w == Window.All ? "" :
        $" WHERE v0 >= {w.From} AND v0 < {w.To}" +
        (w.Cursor != long.MaxValue ? $" AND v4 <= {w.Cursor}" : "");

    static void ReadSql(string path, Window w, ReadOnlySpanAction<T, Window> emit)
    {
        using var db = Open(path, SqliteOpenMode.ReadOnly);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT * FROM data" + Filter(w) +
            (typeof(T) == typeof(Tick) ? " ORDER BY v1" : " ORDER BY v0");
        using var reader = command.ExecuteReader();
        var buffer = new T[Block];
        int n = 0;
        Span<long> values = stackalloc long[T.Fields];
        while (reader.Read())
        {
            for (int j = 0; j < values.Length; j++) values[j] = reader.GetInt64(j);
            buffer[n++] = T.Join(values);
            if (n != Block) continue;
            emit(buffer, Window.All);
            n = 0;
        }
        if (n != 0) emit(buffer.AsSpan(0, n), Window.All);
    }

    static async Task WriteParquet(string path, T[] rows)
    {
        var fields = Names.Select(n => new DataField<long>(n)).ToArray();
        var options = new ParquetOptions { CompressionMethod = CompressionMethod.Zstd,
            CompressionLevel = CompressionLevel.Fastest };
        using var output = File.Create(path);
        await using var writer = await ParquetWriter.CreateAsync(new ParquetSchema(fields), output, options);
        var values = new long[T.Fields];
        var columns = Names.Select(_ => new long[Group]).ToArray();
        for (int i = 0; i < rows.Length; i += Group)
        {
            using var group = writer.CreateRowGroup();
            int count = Math.Min(Group, rows.Length - i);
            for (int j = 0; j < count; j++)
            {
                rows[i + j].Split(values);
                for (int k = 0; k < values.Length; k++) columns[k][j] = values[k];
            }
            for (int k = 0; k < values.Length; k++)
                await group.WriteAsync<long>(fields[k], columns[k].AsMemory(0, count));
        }
    }

    static async Task ReadParquet(string path, Window w, ReadOnlySpanAction<T, Window> emit)
    {
        await using var file = await ParquetReader.CreateAsync(path);
        var fields = file.Schema.GetDataFields();
        var columns = new long[fields.Length][];
        var values = new long[fields.Length];
        var buffer = new T[Block];
        for (int i = 0; i < file.RowGroupCount; i++)
        {
            using var group = file.OpenRowGroupReader(i);
            if (w != Window.All)
            {
                var stats = group.GetStatistics(fields[0]);
                if (stats?.MinValue is long min && min >= w.To ||
                    stats?.MaxValue is long max && max < w.From) continue;
            }
            int count = checked((int)group.RowCount);
            for (int k = 0; k < fields.Length; k++)
            {
                columns[k] ??= new long[Group];
                await group.ReadAsync<long>(fields[k], columns[k].AsMemory(0, count));
            }
            for (int j = 0; j < count; j += Block)
            {
                int n = Math.Min(Block, count - j);
                for (int r = 0; r < n; r++)
                {
                    for (int k = 0; k < fields.Length; k++) values[k] = columns[k][j + r];
                    buffer[r] = T.Join(values);
                }
                emit(buffer.AsSpan(0, n), w);
            }
        }
    }

    static void ReadArrow(string path, Window w, ReadOnlySpanAction<T, Window> emit)
    {
        var db = DuckSession.Get();
        using var command = db.CreateCommand();
        command.UseStreamingMode = true;
        command.CommandText = $"SELECT * FROM read_parquet('{path.Replace("'", "''")}')" + Filter(w);
        using var stream = command.ExecuteArrowStream();
        var buffer = new T[Block];
        var columns = new Int64Array[T.Fields];
        Span<long> values = stackalloc long[T.Fields];
        while (stream.ReadNextRecordBatchAsync().GetAwaiter().GetResult() is { } batch)
        {
            using (batch)
            {
                for (int k = 0; k < columns.Length; k++) columns[k] = (Int64Array)batch.Column(k);
                for (int j = 0; j < batch.Length; j += Block)
                {
                    int n = Math.Min(Block, batch.Length - j);
                    for (int r = 0; r < n; r++)
                    {
                        for (int k = 0; k < columns.Length; k++) values[k] = columns[k].Values[j + r];
                        buffer[r] = T.Join(values);
                    }
                    emit(buffer.AsSpan(0, n), Window.All);
                }
            }
        }
    }
}

static class DuckSession
{
    [ThreadStatic] static DuckDBConnection? connection;

    public static DuckDBConnection Get()
    {
        if (connection != null) return connection;
        connection = new("Data Source=:memory:;threads=1");
        connection.Open();
        return connection;
    }

    public static void Close()
    {
        connection?.Dispose();
        connection = null;
    }
}
