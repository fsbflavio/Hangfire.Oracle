using System;
using System.Data;

using Hangfire.Annotations;

using TH.Hangfire.Oracle;

// In the namespace of Hangfire, like UseSqlServerStorage, so that it is found without another using.
namespace Hangfire
{
    public static class OracleStorageExtensions
    {
        /// <param name="configuration">The Hangfire configuration.</param>
        /// <param name="nameOrConnectionString">A connection string or, on .NET Framework, its name in the configuration file.</param>
        public static IGlobalConfiguration<OracleStorage> UseOracleStorage(
            [NotNull] this IGlobalConfiguration configuration,
            [NotNull] string nameOrConnectionString)
        {
            return configuration.UseOracleStorage(nameOrConnectionString, new OracleStorageOptions());
        }

        /// <param name="configuration">The Hangfire configuration.</param>
        /// <param name="nameOrConnectionString">A connection string or, on .NET Framework, its name in the configuration file.</param>
        /// <param name="options">The storage options.</param>
        public static IGlobalConfiguration<OracleStorage> UseOracleStorage(
            [NotNull] this IGlobalConfiguration configuration,
            [NotNull] string nameOrConnectionString,
            [NotNull] OracleStorageOptions options)
        {
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));

            return configuration.UseStorage(new OracleStorage(nameOrConnectionString, options));
        }

        public static IGlobalConfiguration<OracleStorage> UseOracleStorage(
            [NotNull] this IGlobalConfiguration configuration,
            [NotNull] Func<IDbConnection> connectionFactory)
        {
            return configuration.UseOracleStorage(connectionFactory, new OracleStorageOptions());
        }

        public static IGlobalConfiguration<OracleStorage> UseOracleStorage(
            [NotNull] this IGlobalConfiguration configuration,
            [NotNull] Func<IDbConnection> connectionFactory,
            [NotNull] OracleStorageOptions options)
        {
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));

            return configuration.UseStorage(new OracleStorage(connectionFactory, options));
        }
    }
}
