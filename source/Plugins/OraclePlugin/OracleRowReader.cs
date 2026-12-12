using System.Data.Common;
using JustyBase.PluginCommon.Contracts;
using Oracle.ManagedDataAccess.Types;

namespace OraclePlugin;

/// <summary>
/// Row reader that materializes Oracle LOBs into plain .NET values for the
/// result grid: CLOB/NCLOB become strings, BLOB becomes byte[], RAW already
/// arrives as byte[]. Without this conversion the grid would receive live
/// OracleClob/OracleBlob handles whose text form is not the column value.
/// </summary>
internal sealed class OracleRowReader(DbDataReader reader) : IDatabaseRowReader
{
    public object?[] ReadOneRow()
    {
        var fields = new object?[reader.FieldCount];
        for (int i = 0; i < reader.FieldCount; i++)
        {
            fields[i] = reader.GetValue(i) switch
            {
                DBNull => null,
                OracleClob clob => clob.Value,
                OracleBlob blob => blob.Value,
                OracleString text => text.Value,
                object value => value,
            };
        }

        return fields;
    }
}
