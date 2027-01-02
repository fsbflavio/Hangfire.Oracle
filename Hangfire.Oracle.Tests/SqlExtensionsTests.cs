using System;
using System.Linq;

using Oracle.ManagedDataAccess.Client;

using TH.Hangfire.Oracle.Sql;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class SqlExtensionsTests
    {
        private class Row
        {
            public int Number { get; set; }
            public long? Missing { get; set; } = 7;
            public string Text { get; set; }
            public DateTime? Date { get; set; }
        }

        private static OracleConnection Open()
        {
            var connection = new OracleConnection(OracleSchema.AdminConnectionString);
            connection.Open();
            return connection;
        }

        [OracleFact]
        public void Parameters_AreBoundByName_AsOftenAsTheyAppear()
        {
            using (var connection = Open())
            {
                Assert.Equal("b-a-b", connection.QuerySingle<string>("SELECT :SECOND || '-' || :FIRST || '-' || :SECOND FROM DUAL", new { FIRST = "a", SECOND = "b" }));
                Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM DUAL WHERE :VALUE IS NULL", new { VALUE = (string)null }));
            }
        }

        [OracleFact]
        public void List_BecomesTheValuesOfIn_EvenWhenItIsEmpty()
        {
            using (var connection = Open())
            {
                const string sql = "SELECT N FROM (SELECT LEVEL AS N FROM DUAL CONNECT BY LEVEL <= 20) WHERE N IN :IDS AND N < :IDS_LIMIT ORDER BY N";

                Assert.Equal(new[] { 2, 11, 12 }, connection.Query<int>(sql, new { IDS = new[] { 12, 2, 11, 19 }.Concat(Enumerable.Range(100, 20)), IDS_LIMIT = 15 }));
                Assert.Empty(connection.Query<int>(sql, new { IDS = new int[0], IDS_LIMIT = 15 }));
            }
        }

        [OracleFact]
        public void Columns_GoToThePropertiesWithTheSameName()
        {
            using (var connection = Open())
            {
                var row = connection.QuerySingle<Row>("SELECT 5 AS NUMBER_, 3.0 AS \"Number\", NULL AS MISSING, TO_NCLOB ('é') AS TEXT, TIMESTAMP '2027-01-02 03:04:05' AS \"Date\" FROM DUAL");

                Assert.Equal(3, row.Number);
                Assert.Equal(7, row.Missing);
                Assert.Equal("é", row.Text);
                Assert.Equal(new DateTime(2027, 1, 2, 3, 4, 5), row.Date);
            }
        }

        [OracleFact]
        public void SingleValues_AreConverted_AndNullIsTheDefault()
        {
            using (var connection = Open())
            {
                Assert.Equal(9999999999, connection.ExecuteScalar<long>("SELECT SUM (9999999999) FROM DUAL"));
                Assert.Null(connection.QuerySingle<long?>("SELECT SUM (1) FROM DUAL WHERE 1 = 0"));
                Assert.Equal(0, connection.ExecuteScalar<int>("SELECT NULL FROM DUAL"));
                Assert.Null(connection.QuerySingle<DateTime?>("SELECT NULL FROM DUAL"));
                Assert.Null(connection.QuerySingleOrDefault<string>("SELECT 'a' FROM DUAL WHERE 1 = 0"));
                Assert.Throws<InvalidOperationException>(() => connection.QuerySingle<string>("SELECT 'a' FROM DUAL WHERE 1 = 0"));
                Assert.Throws<InvalidOperationException>(() => connection.QuerySingleOrDefault<int>("SELECT LEVEL FROM DUAL CONNECT BY LEVEL <= 2"));
            }
        }

        [Fact]
        public void CommandOfAConnectionFactory_IsAlsoBoundByName()
        {
            FakeCommand executed = null;

            new FakeConnection(command =>
            {
                executed = command;
                return 1;
            }).Execute("UPDATE T SET A = :A", new { A = 1 });

            Assert.True(executed.BindByName);
            Assert.Equal(1, executed.ParameterValue("A"));
        }
    }
}
