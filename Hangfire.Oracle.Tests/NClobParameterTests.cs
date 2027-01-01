using System;
using System.Data;
using System.Linq;

using Oracle.ManagedDataAccess.Client;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class NClobParameterTests
    {
        private static OracleParameter Add(string value)
        {
            var command = new OracleCommand();
            new NClobParameter(value).AddParameter(command, "VALUE");
            return Assert.Single(command.Parameters.Cast<OracleParameter>());
        }

        [Theory]
        [InlineData("😀")]
        [InlineData("ação")]
        public void TextThatNeedsACharacterSet_IsSentAsNClob(string value)
        {
            Assert.Equal(OracleDbType.NClob, Add(value).OracleDbType);
        }

        [Fact]
        public void OnlyValuesAboveTheVarchar2Limit_AreSentAsNClob()
        {
            Assert.Equal(DbType.String, Add(new string('a', 4000)).DbType);
            Assert.Equal(OracleDbType.NClob, Add(new string('a', 4001)).OracleDbType);
        }

        [Fact]
        public void Null_IsSentAsDBNull()
        {
            Assert.Equal(DBNull.Value, Add(null).Value);
        }
    }
}
