using System.Security.Cryptography;
using System.Text;

namespace Wiaoj.RateLimiting.Internal;

internal static class RequestType<TRequest> {
    internal static readonly string ShortName = Format(typeof(TRequest), qualified: false);
    internal static readonly string MetricName = Format(typeof(TRequest), qualified: true);
    internal static readonly string StorageName = "__request:" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(TypeIdentity(typeof(TRequest)))));

    private static string Format(Type type, bool qualified) {
        if(type.IsArray) return Format(type.GetElementType()!, qualified) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        string label = qualified
            ? $"{definition.Assembly.GetName().Name}:{definition.FullName ?? definition.Name}"
            : definition.Name.Split('`')[0];
        if(!type.IsGenericType) return label;
        return label + "<" + string.Join(", ", type.GetGenericArguments().Select(t => Format(t, qualified))) + ">";
    }

    // Type.ToString() omits the assembly of closed generic arguments. Include it recursively
    // without binding counter keys to assembly versions, cultures or public key tokens.
    private static string TypeIdentity(Type type) {
        if(type.IsArray)
            return TypeIdentity(type.GetElementType()!) + (type.IsSZArray ? "[]" : $"[rank={type.GetArrayRank()}]");
        if(!type.IsGenericType) return $"{type.Assembly.GetName().Name}:{type}";

        StringBuilder identity = new($"{type.Assembly.GetName().Name}:{type.GetGenericTypeDefinition().FullName}");
        foreach(Type argument in type.GetGenericArguments()) {
            string part = TypeIdentity(argument);
            identity.Append('[').Append(part.Length).Append(':').Append(part).Append(']');
        }
        return identity.ToString();
    }
}
