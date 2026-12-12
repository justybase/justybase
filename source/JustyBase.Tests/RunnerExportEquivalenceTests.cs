using System.Data.Common;
using System.IO.Compression;
using System.Text;
using JustyBase.Common.Tools;
using JustyBase.Common.Tools.ImportHelpers;
using JustyBase.Core.Execution;
using JustyBase.ImportExport.Import;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommons;
using ExcelPlugin;
using JustyBase.Services.Documents;
using Microsoft.Data.Sqlite;
using SpreadSheetTasks;

namespace JustyBase.Tests;

/// <summary>
/// Equivalence proof for the export migration: the same export helpers must
/// produce identical output from a live SQLite reader (legacy path) and from
/// <see cref="BatchStreamReader"/> fed by the shared runner (current path).
/// </summary>
public sealed class RunnerExportEquivalenceTests
{
    private const string SelectSql =
        "SELECT id, name, amount, data FROM t ORDER BY id;";

    [Fact]
    public async Task CsvExport_ProducesIdenticalBytesAndProgress()
    {
        string root = CreateTempRoot();
        try
        {
            string dbPath = await CreateDbAsync(root);
            string legacyPath = Path.Combine(root, "legacy.csv");
            string runnerPath = Path.Combine(root, "runner.csv");

            var legacyProgress = await LegacyCsvAsync(dbPath, SelectSql, legacyPath, () => null);
            var runnerProgress = new List<long>();
            await RunnerExportAsync(dbPath, SelectSql, runnerPath,
                (reader, progress) => ExportDbReaderExtensions.HandleCsvOrParquetOutput(reader, runnerPath, null, progress.Add),
                runnerProgress);

            Assert.Equal(await File.ReadAllBytesAsync(legacyPath), await File.ReadAllBytesAsync(runnerPath));
            Assert.Equal(legacyProgress, runnerProgress);
            Assert.Equal([4L], legacyProgress);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CsvExport_MultiResult_ProducesIdenticalFiles()
    {
        string root = CreateTempRoot();
        try
        {
            string dbPath = await CreateDbAsync(root);
            const string sql = "SELECT id FROM t ORDER BY id; SELECT name FROM t ORDER BY id;";
            string legacyPath = Path.Combine(root, "legacy.csv");
            string runnerPath = Path.Combine(root, "runner.csv");

            await LegacyCsvAsync(dbPath, sql, legacyPath, () => null);
            await RunnerExportAsync(dbPath, sql, runnerPath,
                (reader, progress) => ExportDbReaderExtensions.HandleCsvOrParquetOutput(reader, runnerPath, null, progress.Add),
                new List<long>());

            Assert.Equal(await File.ReadAllBytesAsync(legacyPath), await File.ReadAllBytesAsync(runnerPath));
            Assert.Equal(
                await File.ReadAllBytesAsync(legacyPath + "_2"),
                await File.ReadAllBytesAsync(runnerPath + "_2"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CsvGzipExport_ProducesIdenticalDecompressedContent()
    {
        string root = CreateTempRoot();
        try
        {
            string dbPath = await CreateDbAsync(root);
            string legacyPath = Path.Combine(root, "legacy.csv.gz");
            string runnerPath = Path.Combine(root, "runner.csv.gz");

            AdvancedExportOptions GzipOptions() => new()
            {
                Delimiter = ';',
                LineDelimiter = "\n",
                Header = true,
                Encod = new UTF8Encoding(false),
                CompresionType = CompressionEnum.Gzip,
            };

            await LegacyCsvAsync(dbPath, SelectSql, legacyPath, GzipOptions);
            await RunnerExportAsync(dbPath, SelectSql, runnerPath,
                (reader, progress) => ExportDbReaderExtensions.HandleCsvOrParquetOutput(reader, runnerPath, GzipOptions(), progress.Add),
                new List<long>());

            Assert.Equal(await DecompressAsync(legacyPath), await DecompressAsync(runnerPath));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task XlsxExport_ProducesSameSheetsAndCells()
    {
        string root = CreateTempRoot();
        try
        {
            string dbPath = await CreateDbAsync(root);
            string legacyPath = Path.Combine(root, "legacy.xlsx");
            string runnerPath = Path.Combine(root, "runner.xlsx");

            await LegacyExcelAsync(dbPath, SelectSql, legacyPath);
            await RunnerExportAsync(dbPath, SelectSql, runnerPath,
                (reader, _) =>
                {
                    reader.HandleExcelOutput(runnerPath, SelectSql, "Justy", null);
                    return Task.CompletedTask;
                },
                new List<long>());

            Assert.Equal(await ReadWorkbookAsync(legacyPath), await ReadWorkbookAsync(runnerPath));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ParquetExport_ProducesIdenticalBytes()
    {
        string root = CreateTempRoot();
        try
        {
            string dbPath = await CreateDbAsync(root);
            string legacyPath = Path.Combine(root, "legacy.parquet");
            string runnerPath = Path.Combine(root, "runner.parquet");

            await LegacyCsvAsync(dbPath, SelectSql, legacyPath, () => null);
            await RunnerExportAsync(dbPath, SelectSql, runnerPath,
                (reader, progress) => ExportDbReaderExtensions.HandleCsvOrParquetOutput(reader, runnerPath, null, progress.Add),
                new List<long>());

            Assert.Equal(await File.ReadAllBytesAsync(legacyPath), await File.ReadAllBytesAsync(runnerPath));
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static async Task<List<long>> LegacyCsvAsync(
        string dbPath, string sql, string outPath, Func<AdvancedExportOptions?> optionsFactory)
    {
        var progress = new List<long>();
        await using var connection = OpenConnection(dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        await ExportDbReaderExtensions.HandleCsvOrParquetOutput(reader, outPath, optionsFactory(), progress.Add);
        return progress;
    }

    private static async Task LegacyExcelAsync(string dbPath, string sql, string outPath)
    {
        await using var connection = OpenConnection(dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        reader.HandleExcelOutput(outPath, sql, "Justy", null);
    }

    /// <summary>
    /// Runs the runner the way the execution-service consumer does: pull the
    /// first batch, hand the remaining stream to <see cref="BatchStreamReader"/>,
    /// let the export helper consume it (including its internal NextResult loop).
    /// </summary>
    private static async Task RunnerExportAsync(
        string dbPath,
        string sql,
        string outPath,
        Func<DbDataReader, List<long>, Task> export,
        List<long> progress)
    {
        var backend = new RunnerStatementBackend(ConnectionFactory(dbPath));
        var runner = new SqlExecutionRunner(backend);
        var enumerator = runner.RunStreamingAsync(new SqlExecutionRequest([sql])).GetAsyncEnumerator();
        try
        {
            Assert.True(await enumerator.MoveNextAsync()); // Started
            Assert.True(await enumerator.MoveNextAsync()); // first Batch
            var first = Assert.IsType<SqlExecutionEvent.Batch>(enumerator.Current);
            using var fakeReader = new BatchStreamReader(enumerator, first);

            await export(fakeReader, progress);

            Assert.IsType<SqlExecutionEvent.Completed>(fakeReader.EndEvent);
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
    }

    private static Task<string> ReadWorkbookAsync(string path)
    {
        var factory = new SpreadSheetSourceFactory();
        using IImportSource source = factory.OpenSource(path, null);
        var builder = new StringBuilder();
        foreach (string sheet in source.GetSheetNames())
        {
            builder.Append('[').Append(sheet).Append(']').Append('\n');
            source.ActualSheetName = sheet;
            while (source.Read())
            {
                builder.Append(string.Join("\u001f", Enumerable.Range(0, source.FieldCount)
                    .Select(i => source.GetCellText(i) ?? "<null>")));
                builder.Append('\n');
            }
        }
        return Task.FromResult(builder.ToString());
    }

    private static async Task<string> DecompressAsync(string path)
    {
        await using var file = File.OpenRead(path);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static SqliteConnection OpenConnection(string dbPath)
    {
        var connection = new SqliteConnection($"Data Source={dbPath}");
        connection.Open();
        return connection;
    }

    private static Func<DbConnection> ConnectionFactory(string dbPath) => () => OpenConnection(dbPath);

    private static async Task<string> CreateDbAsync(string root)
    {
        string dbPath = Path.Combine(root, "test.db");
        await using var connection = OpenConnection(dbPath);
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE t (id INTEGER, name TEXT, amount REAL, data BLOB);
            INSERT INTO t VALUES (1, 'ala', 1.5, X'00FF');
            INSERT INTO t VALUES (2, NULL, NULL, NULL);
            INSERT INTO t VALUES (3, 'a|b;c', -2.25, X'0102');
            INSERT INTO t VALUES (4, 'zażółć', 0.0, X'');
            """;
        await command.ExecuteNonQueryAsync();
        return dbPath;
    }

    private static string CreateTempRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), $"justybase-export-equiv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDelete(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // best effort cleanup
        }
        catch (UnauthorizedAccessException)
        {
            // best effort cleanup
        }
    }
}
