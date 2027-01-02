using System;
using System.Data;

namespace TH.Hangfire.Oracle
{
    /// <summary>Gives every command a timeout, which a command can still replace with its own.</summary>
    internal sealed class CommandTimeoutConnection : IDbConnection
    {
        private readonly IDbConnection _connection;
        private readonly int _timeoutInSeconds;

        public CommandTimeoutConnection(IDbConnection connection, TimeSpan timeout)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));

            // Rounded up, because zero means no timeout.
            _timeoutInSeconds = (int)Math.Ceiling(timeout.TotalSeconds);
        }

        public string ConnectionString
        {
            get => _connection.ConnectionString;
            set => _connection.ConnectionString = value;
        }

        public int ConnectionTimeout => _connection.ConnectionTimeout;
        public string Database => _connection.Database;
        public ConnectionState State => _connection.State;

        public IDbCommand CreateCommand()
        {
            var command = _connection.CreateCommand();
            command.CommandTimeout = _timeoutInSeconds;
            return command;
        }

        public IDbTransaction BeginTransaction() => _connection.BeginTransaction();
        public IDbTransaction BeginTransaction(IsolationLevel il) => _connection.BeginTransaction(il);
        public void ChangeDatabase(string databaseName) => _connection.ChangeDatabase(databaseName);
        public void Open() => _connection.Open();
        public void Close() => _connection.Close();
        public void Dispose() => _connection.Dispose();
    }
}
