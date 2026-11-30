using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Serialization;

namespace BookingApi.Models;

/// <summary>
/// Parses query string enum values case-insensitively across both C# enum member names
/// (e.g. <c>PendingApproval</c>) and <see cref="JsonStringEnumMemberNameAttribute"/> wire values
/// (e.g. <c>pending_approval</c>).
/// </summary>
public static class EnumQueryParser
{
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, object>> Cache = new();

    public static bool TryParseEnum<TEnum>(string? rawValue, out TEnum parsed)
        where TEnum : struct, Enum
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        var map = Cache.GetOrAdd(typeof(TEnum), static enumType =>
        {
            var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var value = field.GetValue(null);
                if (value is null)
                {
                    continue;
                }

                dict[field.Name] = value;

                var wireAttr = field.GetCustomAttribute<JsonStringEnumMemberNameAttribute>();
                if (!string.IsNullOrWhiteSpace(wireAttr?.Name))
                {
                    dict[wireAttr.Name.Trim()] = value;
                }
            }

            return dict;
        });

        if (map.TryGetValue(rawValue.Trim(), out var matched))
        {
            parsed = (TEnum)matched;
            return true;
        }

        return false;
    }
}
