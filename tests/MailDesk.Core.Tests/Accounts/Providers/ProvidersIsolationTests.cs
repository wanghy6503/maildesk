using System.Reflection;
using System.Reflection.Emit;
using MailDesk.Core.Accounts.Providers;

namespace MailDesk.Core.Tests.Accounts.Providers;

/// <summary>
/// 證明供應者描述與自動帶入不可能連線、查 DNS、讀寫檔案或讀取時鐘：
/// 掃描命名空間中每個型別的簽章與每個方法本體的 IL，所有用到的型別都必須在允許的清單中。
/// 這比替換網路的替身更強：替身只能證明測試走過的路徑沒有連線，這裡涵蓋所有程式碼。
/// </summary>
public sealed class ProvidersIsolationTests
{
    private const string ProvidersNamespace = "MailDesk.Core.Accounts.Providers";

    private static readonly HashSet<string> AllowedNamespaces = new(StringComparer.Ordinal)
    {
        "System",
        "System.Collections.Frozen",
        "System.Collections.Generic",
        "System.Collections.ObjectModel",
        "System.Diagnostics.CodeAnalysis",
        "System.Globalization",
        "System.Linq",
        "System.Runtime.CompilerServices",
        "System.Text",
        "MailDesk.Core.Accounts",
        ProvidersNamespace,
    };

    // System 命名空間中會讀取環境、時鐘或啟動外部動作的型別
    private static readonly HashSet<Type> ForbiddenTypes =
    [
        typeof(DateTime),
        typeof(DateTimeOffset),
        typeof(TimeProvider),
        typeof(Environment),
        typeof(AppContext),
        typeof(AppDomain),
        typeof(Console),
        typeof(Random),
        typeof(Activator),
    ];

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => opCode.Value);

    [Fact]
    public void The_providers_namespace_has_types_to_inspect()
    {
        Type[] types = ProviderTypes(typeof(ProviderAutofill).Assembly);

        Assert.Contains(typeof(ProviderAutofill), types);
        Assert.Contains(typeof(MailProviders), types);
        Assert.Contains(typeof(MailProviderDescriptor), types);
    }

    [Fact]
    public void Providers_use_no_network_file_clock_or_environment_api()
    {
        List<string> violations = FindViolations(ProviderTypes(typeof(ProviderAutofill).Assembly));

        Assert.True(violations.Count == 0, "Disallowed references:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_inspection_detects_network_file_and_clock_use()
    {
        List<string> violations = FindViolations([typeof(UsesForbiddenApis)]);

        Assert.Contains(violations, v => v.Contains("System.Net.Dns", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("System.IO.File", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("System.DateTime", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("System.Net.Http.HttpClient", StringComparison.Ordinal));
    }

    private static Type[] ProviderTypes(Assembly assembly) =>
        [.. assembly.GetTypes().Where(type => type.Namespace == ProvidersNamespace)];

    private static List<string> FindViolations(IEnumerable<Type> types)
    {
        var violations = new List<string>();
        foreach (Type type in types)
        {
            CheckType(type.BaseType, $"{type} base type", violations);
            foreach (Type implemented in type.GetInterfaces())
            {
                CheckType(implemented, $"{type} interface", violations);
            }

            const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (FieldInfo field in type.GetFields(All))
            {
                CheckType(field.FieldType, $"{type}.{field.Name}", violations);
            }

            foreach (MethodBase method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                string where = $"{type}.{method.Name}";
                if (method.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
                {
                    violations.Add($"{where} calls native code");
                }

                if (method is MethodInfo info)
                {
                    CheckType(info.ReturnType, where, violations);
                }

                foreach (ParameterInfo parameter in method.GetParameters())
                {
                    CheckType(parameter.ParameterType, where, violations);
                }

                CheckBody(method, where, violations);
            }
        }

        return violations;
    }

    private static void CheckBody(MethodBase method, string where, List<string> violations)
    {
        MethodBody? body = method.GetMethodBody();
        if (body is null)
        {
            return;
        }

        foreach (LocalVariableInfo local in body.LocalVariables)
        {
            CheckType(local.LocalType, where, violations);
        }

        byte[] il = body.GetILAsByteArray() ?? [];
        Type[]? typeArguments = method.DeclaringType is { IsGenericType: true } declaring ? declaring.GetGenericArguments() : null;
        Type[]? methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        int position = 0;
        while (position < il.Length)
        {
            short value = il[position] == 0xFE ? (short)(0xFE00 | il[position + 1]) : il[position];
            OpCode opCode = OpCodesByValue[value];
            position += opCode.Size;
            switch (opCode.OperandType)
            {
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                    int token = BitConverter.ToInt32(il, position);
                    MemberInfo? member = method.Module.ResolveMember(token, typeArguments, methodArguments);
                    CheckMember(member, where, violations);
                    break;
                default:
                    break;
            }

            position += OperandSize(opCode, il, position);
        }
    }

    private static int OperandSize(OpCode opCode, byte[] il, int position) => opCode.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
        _ => 4,
    };

    private static void CheckMember(MemberInfo? member, string where, List<string> violations)
    {
        switch (member)
        {
            case Type type:
                CheckType(type, where, violations);
                break;
            case MethodBase method:
                CheckType(method.DeclaringType, where, violations);
                if (method.IsGenericMethod)
                {
                    foreach (Type argument in method.GetGenericArguments())
                    {
                        CheckType(argument, where, violations);
                    }
                }

                if (method is MethodInfo info)
                {
                    CheckType(info.ReturnType, where, violations);
                }

                foreach (ParameterInfo parameter in method.GetParameters())
                {
                    CheckType(parameter.ParameterType, where, violations);
                }

                break;
            case FieldInfo field:
                CheckType(field.DeclaringType, where, violations);
                CheckType(field.FieldType, where, violations);
                break;
            default:
                break;
        }
    }

    private static void CheckType(Type? type, string where, List<string> violations)
    {
        if (type is null || type.IsGenericParameter)
        {
            return;
        }

        if (type.HasElementType)
        {
            CheckType(type.GetElementType(), where, violations);
            return;
        }

        if (type.IsGenericType && !type.IsGenericTypeDefinition)
        {
            foreach (Type argument in type.GetGenericArguments())
            {
                CheckType(argument, where, violations);
            }

            type = type.GetGenericTypeDefinition();
        }

        // 編譯器在同一個組件中產生的輔助型別（例如字串 switch 的雜湊函式）
        bool compilerGenerated = type.Assembly == typeof(ProviderAutofill).Assembly && type.Name.StartsWith('<');
        if (compilerGenerated)
        {
            return;
        }

        string? ns = type.DeclaringType is { } outer ? OuterMost(outer).Namespace : type.Namespace;
        if (ns is null || !AllowedNamespaces.Contains(ns) || ForbiddenTypes.Contains(type))
        {
            violations.Add($"{where} uses {type.FullName}");
        }
    }

    private static Type OuterMost(Type type) => type.DeclaringType is { } outer ? OuterMost(outer) : type;

    // 只用來確認檢查真的抓得到違規的型別；永遠不會被執行
    private static class UsesForbiddenApis
    {
        public static System.Net.IPHostEntry Resolve() => System.Net.Dns.GetHostEntry("example.com");

        public static string Read() => File.ReadAllText("example.txt");

        public static DateTime Now() => DateTime.UtcNow;

        public static System.Net.Http.HttpClient Client() => new System.Net.Http.HttpClient();
    }
}
