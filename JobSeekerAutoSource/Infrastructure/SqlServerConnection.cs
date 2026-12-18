using Microsoft.Data.SqlClient;
using System.Text.RegularExpressions;

namespace JobSeekerAutoSource.Infrastructure;

internal static class SqlServerConnection
{
    public static string ForDevelopment(string connection)
    {
        // Only MonsterASP's internal database names require a different route off-site.
        var settings = new SqlConnectionStringBuilder(connection);
        var host = Regex.Match(settings.DataSource, @"^(db[0-9]+)\.databaseasp\.net$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!host.Success) return connection;

        settings.DataSource = $"{host.Groups[1].Value}.public.databaseasp.net";
        settings.Encrypt = SqlConnectionEncryptOption.Mandatory;
        settings.TrustServerCertificate = false;
        return settings.ConnectionString;
    }
}
