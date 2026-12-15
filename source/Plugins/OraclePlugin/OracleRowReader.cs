using System.Data.Common;
using JustyBase.PluginCommon.Contracts;

namespace OraclePlugin;

/// <summary>
/// Row reader for Oracle results. LOB materialization happens in the driver
/// host sidecar (CLOB/NCLOB arrive as strings, BLOB as byte[] over IPC), so
/// this reader only normalizes DBNull to null for the result grid.
/// </summary>
internal sealed class OracleRowReader(DbDataReader reader) : IDatabaseRowReader
{
    public object?[] ReadOneRow()
    {
        var fields = new object?[reader.FieldCount];
        for (int i = 0; i < reader.FieldCount; i++)
        {
            fields[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        }

        return fields;
    }
}
