using System;
using System.Data;
using System.Globalization;

namespace TH.Hangfire.Oracle.Sql
{
    /// <summary>A number that the command returns in a parameter.</summary>
    internal class OutputParameter
    {
        private IDbDataParameter _parameter;

        public int Value => Convert.ToInt32(_parameter.Value, CultureInfo.InvariantCulture);

        public void AddParameter(IDbCommand command, string name)
        {
            _parameter = command.CreateParameter();
            _parameter.ParameterName = name;
            _parameter.DbType = DbType.Int32;
            _parameter.Direction = ParameterDirection.Output;
            command.Parameters.Add(_parameter);
        }
    }
}
