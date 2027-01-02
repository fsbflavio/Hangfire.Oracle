using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

using Oracle.ManagedDataAccess.Client;

namespace TH.Hangfire.Oracle.Sql
{
    /// <summary>
    /// Runs commands whose parameters are the properties of an object. A list becomes the values of an IN, and the
    /// columns of a row go to the properties with the same name.
    /// </summary>
    internal static class SqlExtensions
    {
        private const int MaxVarchar2Length = 4000;

        private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new ConcurrentDictionary<Type, PropertyInfo[]>();

        public static int Execute(this IDbConnection connection, string sql, object parameters = null, int? commandTimeout = null)
        {
            return Run(connection, sql, parameters, commandTimeout, command => command.ExecuteNonQuery());
        }

        public static void ExecuteForEach<T>(this IDbConnection connection, string sql, IEnumerable<T> rows)
        {
            foreach (var row in rows)
            {
                connection.Execute(sql, row);
            }
        }

        public static T ExecuteScalar<T>(this IDbConnection connection, string sql, object parameters = null)
        {
            return Run(connection, sql, parameters, null, command => (T)(ConvertTo(typeof(T), command.ExecuteScalar()) ?? default(T)));
        }

        public static List<T> Query<T>(this IDbConnection connection, string sql, object parameters = null)
        {
            return Run(connection, sql, parameters, null, command =>
            {
                using (var reader = command.ExecuteReader())
                {
                    var read = IsSingleValue(typeof(T)) ? ReadValue<T> : RowReader<T>(reader);
                    var result = new List<T>();

                    while (reader.Read())
                    {
                        result.Add(read(reader));
                    }

                    return result;
                }
            });
        }

        public static T QuerySingle<T>(this IDbConnection connection, string sql, object parameters = null) =>
            connection.Query<T>(sql, parameters).Single();

        public static T QuerySingleOrDefault<T>(this IDbConnection connection, string sql, object parameters = null) =>
            connection.Query<T>(sql, parameters).SingleOrDefault();

        // The public methods that take a connection also accept one that is not open.
        private static T Run<T>(IDbConnection connection, string sql, object parameters, int? commandTimeout, Func<IDbCommand, T> run)
        {
            var wasClosed = connection.State == ConnectionState.Closed;

            try
            {
                if (wasClosed) connection.Open();

                using (var command = CreateCommand(connection, sql, parameters, commandTimeout))
                {
                    return run(command);
                }
            }
            finally
            {
                if (wasClosed) connection.Close();
            }
        }

        private static IDbCommand CreateCommand(IDbConnection connection, string sql, object parameters, int? commandTimeout)
        {
            var command = connection.CreateCommand();

            try
            {
                BindByName(command);
                command.CommandText = sql;
                if (commandTimeout.HasValue) command.CommandTimeout = commandTimeout.Value;

                if (parameters != null)
                {
                    foreach (var property in PropertiesOf(parameters.GetType()))
                    {
                        AddParameter(command, property.Name, property.GetValue(parameters));
                    }
                }

                return command;
            }
            catch
            {
                command.Dispose();
                throw;
            }
        }

        // ODP.NET binds by position by default, and a connection factory can return a wrapper around its command.
        private static void BindByName(IDbCommand command)
        {
            if (command is OracleCommand oracleCommand)
            {
                oracleCommand.BindByName = true;
                return;
            }

            var property = command.GetType().GetProperty(nameof(OracleCommand.BindByName), typeof(bool));
            if (property?.CanWrite == true) property.SetValue(command, true);
        }

        private static void AddParameter(IDbCommand command, string name, object value)
        {
            switch (value)
            {
                case NClobParameter nclob:
                    nclob.AddParameter(command, name);
                    return;
                case OutputParameter output:
                    output.AddParameter(command, name);
                    return;
                case IEnumerable list when !(value is string):
                    AddList(command, name, list);
                    return;
            }

            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;

            // Oracle keeps a version of the statement for each range of sizes, so short texts all use the same one.
            if (value is string text && text.Length <= MaxVarchar2Length) parameter.Size = MaxVarchar2Length;

            command.Parameters.Add(parameter);
        }

        private static void AddList(IDbCommand command, string name, IEnumerable list)
        {
            var names = new List<string>();

            foreach (var item in list)
            {
                var itemName = name + "_" + names.Count.ToString(CultureInfo.InvariantCulture);
                AddParameter(command, itemName, item);
                names.Add(":" + itemName);
            }

            // No row matches IN (NULL), and an empty IN is not valid.
            var values = names.Count == 0 ? "NULL" : string.Join(", ", names);
            command.CommandText = Regex.Replace(command.CommandText, $@":{name}\b", $"({values})");
        }

        private static bool IsSingleValue(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type.IsPrimitive || type == typeof(string) || type == typeof(DateTime);
        }

        private static T ReadValue<T>(IDataRecord record) => (T)(ConvertTo(typeof(T), record.GetValue(0)) ?? default(T));

        private static Func<IDataRecord, T> RowReader<T>(IDataRecord record)
        {
            var properties = Enumerable.Range(0, record.FieldCount)
                .Select(i => PropertiesOf(typeof(T)).FirstOrDefault(p => p.Name.Equals(record.GetName(i), StringComparison.OrdinalIgnoreCase)))
                .ToArray();

            return row =>
            {
                var result = Activator.CreateInstance<T>();

                for (var i = 0; i < properties.Length; i++)
                {
                    if (properties[i] == null) continue;

                    var value = ConvertTo(properties[i].PropertyType, row.GetValue(i));
                    if (value != null) properties[i].SetValue(result, value);
                }

                return result;
            };
        }

        private static object ConvertTo(Type type, object value)
        {
            return value == null || value is DBNull
                ? null
                : Convert.ChangeType(value, Nullable.GetUnderlyingType(type) ?? type, CultureInfo.InvariantCulture);
        }

        private static PropertyInfo[] PropertiesOf(Type type) => Properties.GetOrAdd(type, t => t.GetProperties());
    }
}
