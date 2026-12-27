using System.Globalization;

namespace WinNewsWire.Miniflux;

public static class Miniflux
{
    public static Uri? NormalizedEndpointUrl(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        text = text.TrimEnd('/');
        if (text.EndsWith("/v1", StringComparison.Ordinal)) text = text[..^3].TrimEnd('/');
        return Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0
            && uri.Query.Length == 0 && uri.Fragment.Length == 0 ? uri : null;
    }

    public static string CredentialServer(Uri endpoint)
        => endpoint.IdnHost.ToLowerInvariant() + (endpoint.IsDefaultPort ? "" : ":" + endpoint.Port.ToString(CultureInfo.InvariantCulture))
            + endpoint.AbsolutePath.TrimEnd('/');
}

public sealed class MinifluxVersion(params long[] components) : IComparable<MinifluxVersion>, IEquatable<MinifluxVersion>
{
    private readonly long[] _components = [.. components];

    public static MinifluxVersion? Parse(string? text)
    {
        var parts = text?.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts is null || parts.Length == 0) return null;
        var numbers = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var digits = parts[i].AsSpan();
            int length = 0;
            while (length < digits.Length && char.IsAsciiDigit(digits[length])) length++;
            if (!long.TryParse(digits[..length], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return null;
        }
        return new(numbers);
    }

    public int CompareTo(MinifluxVersion? other)
    {
        if (other is null) return 1;
        for (int i = 0; i < Math.Max(_components.Length, other._components.Length); i++)
        {
            var comparison = (i < _components.Length ? _components[i] : 0)
                .CompareTo(i < other._components.Length ? other._components[i] : 0);
            if (comparison != 0) return comparison;
        }
        return 0;
    }

    public bool Equals(MinifluxVersion? other) => other is not null && CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is MinifluxVersion other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        var length = _components.Length;
        while (length > 0 && _components[length - 1] == 0) length--;
        for (int i = 0; i < length; i++) hash.Add(_components[i]);
        return hash.ToHashCode();
    }
}
