using JustyBase.PluginCommon.Enums;
using JustyBase.ImportExport.Import;
using JustyBase.PluginCommon.Contracts;
using System.Data;
using System.Data.Common;

namespace JustyBase.Helpers.Importers;

public sealed class OracleImportHelper
{
    /// <summary>
    /// Imports rows through any <see cref="DbConnection"/> (in practice the
    /// out-of-process Oracle driver host): one parameterized INSERT per row
    /// inside a transaction. This replaces the former OracleBulkCopy path —
    /// bulk copy cannot cross the IPC boundary, so rows are streamed instead.
    /// </summary>
    public static async Task OracleImportExecute(DbConnection connection, IImportJob importJob, string tableName, Action<string>? progress, bool tableExists = false)
    {
        await Task.Run(() =>
        {
            if (!tableExists)
            {
                string[] headers = importJob.ReturnHeadersWithDataTypes(DatabaseKind.Oracle);
                string SQL = $"CREATE TABLE {tableName} ({string.Join(',', headers)})";
                using DbCommand cmd = connection.CreateCommand();
                cmd.CommandText = SQL;
                cmd.ExecuteNonQuery();
            }

            using IDataReader reader = importJob.AsReader;
            var columnCount = reader.FieldCount;
            var placeholders = string.Join(", ", Enumerable.Range(0, columnCount).Select(static _ => "?"));

            using DbTransaction transaction = connection.BeginTransaction();
            try
            {
                using DbCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"INSERT INTO {tableName} VALUES ({placeholders})";

                var parameters = new DbParameter[columnCount];
                for (var i = 0; i < columnCount; i++)
                {
                    parameters[i] = command.CreateParameter();
                    command.Parameters.Add(parameters[i]);
                }

                long copied = 0;
                while (reader.Read())
                {
                    for (var i = 0; i < columnCount; i++)
                    {
                        var value = reader.IsDBNull(i) ? DBNull.Value : reader.GetValue(i);
                        parameters[i].Value = value;
                        if (value is not DBNull)
                            parameters[i].DbType = DbTypeOf(value);
                    }

                    command.ExecuteNonQuery();
                    copied++;
                    if (copied % 10_000 == 0)
                        progress?.Invoke($"Copied {copied:N0}");
                }

                transaction.Commit();
            }
            catch
            {
                try { transaction.Rollback(); } catch { }
                throw;
            }
        });
    }

    private static DbType DbTypeOf(object value) => value switch
    {
        string => DbType.String,
        int => DbType.Int32,
        long => DbType.Int64,
        short => DbType.Int16,
        decimal => DbType.Decimal,
        double => DbType.Double,
        float => DbType.Single,
        bool => DbType.Boolean,
        DateTime => DbType.DateTime,
        byte[] => DbType.Binary,
        Guid => DbType.Guid,
        _ => DbType.Object,
    };
}
