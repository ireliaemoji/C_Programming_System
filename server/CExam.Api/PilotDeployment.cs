using System.Security.Cryptography.X509Certificates;
using MySqlConnector;

internal static class PilotDeployment
{
    internal static bool IsReserved(string name) =>
        name.Equals("student", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("teacher", StringComparison.OrdinalIgnoreCase);

    internal static async Task ValidateAsync(IConfiguration config, string connectionString)
    {
        var endpoints = config.GetSection("Kestrel:Endpoints").GetChildren().ToArray();
        if (endpoints.Length != 1 || !Uri.TryCreate(endpoints[0]["Url"], UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || url.AbsolutePath != "/" || url.UserInfo != ""
            || url.Query != "" || url.Fragment != "" || url.Port <= 0)
            throw new InvalidOperationException("Pilot requires one HTTPS Kestrel endpoint.");
        var path = endpoints[0]["Certificate:Path"];
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Pilot requires an absolute PFX certificate path.");
        using var cert = X509CertificateLoader.LoadPkcs12FromFile(path, endpoints[0]["Certificate:Password"],
            X509KeyStorageFlags.EphemeralKeySet);
        if (!cert.HasPrivateKey || cert.NotBefore > DateTime.Now || cert.NotAfter <= DateTime.Now)
            throw new InvalidOperationException("Pilot requires a current certificate with a private key.");

        var db = new MySqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(db.Database) || string.IsNullOrWhiteSpace(db.UserID)
            || string.IsNullOrEmpty(db.Password) || db.UserID.Equals("root", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Pilot requires a named database and a non-root account with a password.");
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        using var query = new MySqlCommand("""
            SELECT COUNT(*) FROM information_schema.tables
            WHERE table_schema=DATABASE() AND table_name='app_users'
            """, connection);
        if (Convert.ToInt64(await query.ExecuteScalarAsync()) == 0) return;
        query.CommandText = "SELECT username FROM app_users WHERE username IN ('student','teacher')";
        using var rows = await query.ExecuteReaderAsync();
        while (await rows.ReadAsync())
            if (IsReserved(rows.GetString(0)))
                throw new InvalidOperationException("Pilot database contains reserved demo usernames. Use a separate database.");
    }
}
