namespace InkFlow.Core.Sync;

public sealed record SeafileConnectionProfile(Uri ServerUri, string Token)
{
    public static SeafileConnectionProfile Create(
        string serverAddress,
        string token,
        bool allowHttp = false)
    {
        if (string.IsNullOrWhiteSpace(serverAddress))
        {
            throw new ArgumentException("Server address must not be empty.", nameof(serverAddress));
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("Token must not be empty.", nameof(token));
        }

        if (token.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            throw new ArgumentException("Token contains invalid control characters.", nameof(token));
        }

        var trimmedAddress = serverAddress.Trim();
        if (!Uri.TryCreate(trimmedAddress, UriKind.Absolute, out var parsedUri))
        {
            throw new ArgumentException("Server address must be a valid absolute URI.", nameof(serverAddress));
        }

        var isHttps = string.Equals(parsedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isHttp = string.Equals(parsedUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        if (!isHttps && !(allowHttp && isHttp))
        {
            throw new ArgumentException("Server address must use HTTPS.", nameof(serverAddress));
        }

        if (string.IsNullOrWhiteSpace(parsedUri.Host))
        {
            throw new ArgumentException("Server address must contain a valid host.", nameof(serverAddress));
        }

        if (!string.IsNullOrEmpty(parsedUri.UserInfo))
        {
            throw new ArgumentException("Server address must not contain embedded user credentials.", nameof(serverAddress));
        }

        if (!string.IsNullOrEmpty(parsedUri.Query) || !string.IsNullOrEmpty(parsedUri.Fragment))
        {
            throw new ArgumentException("Server address must not contain a query string or fragment.", nameof(serverAddress));
        }

        var builder = new UriBuilder(parsedUri);
        if (!builder.Path.EndsWith('/'))
        {
            builder.Path += "/";
        }

        return new SeafileConnectionProfile(builder.Uri, token);
    }
}

public interface IConnectionStore
{
    void Save(SeafileConnectionProfile profile);
    SeafileConnectionProfile? Load();
    void Forget();
}
