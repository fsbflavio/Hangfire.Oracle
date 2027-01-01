using System;
using System.Data;
using System.Linq;

using Dapper;

using Oracle.ManagedDataAccess.Client;

namespace TH.Hangfire.Oracle
{
    /// <summary>A value for an NCLOB column.</summary>
    internal class NClobParameter : SqlMapper.ICustomQueryParameter
    {
        // The limit of VARCHAR2 in SQL, unless the database has MAX_STRING_SIZE=EXTENDED.
        private const int MaxVarchar2Length = 4000;

        private readonly string _value;

        public NClobParameter(string value)
        {
            _value = value;
        }

        public void AddParameter(IDbCommand command, string name)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;

            if (parameter is OracleParameter oracleParameter && !FitsVarchar2(_value))
            {
                oracleParameter.OracleDbType = OracleDbType.NClob;
            }
            else
            {
                parameter.DbType = DbType.String;
            }

            parameter.Value = (object)_value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        // Each NCLOB parameter creates a temporary LOB, which short values can avoid. A VARCHAR2 goes
        // through the database character set, and only ASCII is the same in all of them.
        private static bool FitsVarchar2(string value)
        {
            return value == null || (value.Length <= MaxVarchar2Length && value.All(c => c <= '\x7f'));
        }
    }
}
