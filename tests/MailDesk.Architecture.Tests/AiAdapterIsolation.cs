using System.Reflection;
using System.Reflection.Emit;
using MailDesk.Core.Ai;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 找出在允許的命名空間之外呼叫 AI 配接器的地方：讀取每個方法的 IL，凡是呼叫、取得委派或取得方法把手的目標是
/// <see cref="IAiProviderAdapter"/> 宣告的成員，或是配接器實作這些成員的方法，就是一個違規。
/// 建構配接器（相依注入的註冊）與配接器自己呼叫自己的成員都不算。
/// </summary>
internal static class AiAdapterIsolation
{
    private static readonly OpCode[] OneByteCodes = new OpCode[0x100];
    private static readonly OpCode[] TwoByteCodes = new OpCode[0x100];

    static AiAdapterIsolation()
    {
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var code = (OpCode)field.GetValue(null)!;
            ushort value = (ushort)code.Value;
            if (value < 0x100)
            {
                OneByteCodes[value] = code;
            }
            else if ((value & 0xFF00) == 0xFE00)
            {
                TwoByteCodes[value & 0xFF] = code;
            }
        }
    }

    /// <summary>
    /// 掃描組件中的所有型別。命名空間是 <paramref name="allowedNamespace"/>（或它的子命名空間）的型別可以呼叫配接器。
    /// </summary>
    /// <returns>違規的說明：呼叫端的型別與方法、被呼叫的成員。</returns>
    public static List<string> FindViolations(IEnumerable<Assembly> assemblies, string allowedNamespace)
    {
        Assembly[] scanned = [.. assemblies];
        Type[] types = [.. scanned.SelectMany(LoadableTypes)];
        HashSet<(Module, int)> adapterMembers = AdapterMembers(types);
        var violations = new List<string>();
        foreach (Type type in types)
        {
            if (IsAllowed(type, allowedNamespace))
            {
                continue;
            }

            foreach (MethodBase method in DeclaredMethods(type))
            {
                foreach (MethodBase target in Targets(method))
                {
                    if (adapterMembers.Contains((target.Module, target.MetadataToken)) && !IsSelf(type, target.DeclaringType))
                    {
                        violations.Add($"{type.FullName}.{method.Name} uses {target.DeclaringType?.FullName}.{target.Name}");
                    }
                }
            }
        }

        return violations;
    }

    private static bool IsAllowed(Type type, string allowedNamespace) =>
        type.Namespace is { } name && (name == allowedNamespace || name.StartsWith(allowedNamespace + ".", StringComparison.Ordinal));

    /// <summary>配接器（或它的巢狀型別，例如非同步方法的狀態機）呼叫自己的成員。</summary>
    private static bool IsSelf(Type caller, Type? declaring)
    {
        for (Type? current = caller; current is not null; current = current.DeclaringType)
        {
            if (current == declaring)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>介面宣告的成員，以及每個實作型別中實作它們的方法。</summary>
    private static HashSet<(Module, int)> AdapterMembers(IEnumerable<Type> types)
    {
        Type contract = typeof(IAiProviderAdapter);
        HashSet<(Module, int)> members = [.. contract.GetMethods().Select(m => (m.Module, m.MetadataToken))];
        foreach (Type type in types.Where(t => t is { IsInterface: false, IsAbstract: false } && contract.IsAssignableFrom(t) && !t.ContainsGenericParameters))
        {
            foreach (MethodInfo implementation in type.GetInterfaceMap(contract).TargetMethods)
            {
                members.Add((implementation.Module, implementation.MetadataToken));
            }
        }

        return members;
    }

    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }

    private static IEnumerable<MethodBase> DeclaredMethods(Type type)
    {
        const BindingFlags all = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        return type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all));
    }

    /// <summary>方法的 IL 中以方法為運算元的指令（呼叫、建立委派、取得把手）的目標。</summary>
    private static List<MethodBase> Targets(MethodBase method)
    {
        var targets = new List<MethodBase>();
        byte[]? il;
        try
        {
            il = method.GetMethodBody()?.GetILAsByteArray();
        }
        catch (Exception exception) when (exception is BadImageFormatException or InvalidOperationException)
        {
            return targets;
        }

        if (il is null)
        {
            return targets;
        }

        Type[]? typeArguments = method.DeclaringType is { IsGenericType: true } generic ? generic.GetGenericArguments() : null;
        Type[]? methodArguments = method is MethodInfo { IsGenericMethod: true } ? method.GetGenericArguments() : null;
        int position = 0;
        while (position < il.Length)
        {
            byte first = il[position++];
            OpCode code = first == 0xFE ? TwoByteCodes[il[position++]] : OneByteCodes[first];
            int size = OperandSize(code.OperandType, il, position);
            if (code.OperandType is OperandType.InlineMethod or OperandType.InlineTok
                && Resolve(method.Module, BitConverter.ToInt32(il, position), typeArguments, methodArguments) is { } target)
            {
                targets.Add(target);
            }

            position += size;
        }

        return targets;
    }

    private static MethodBase? Resolve(Module module, int token, Type[]? typeArguments, Type[]? methodArguments)
    {
        try
        {
            return module.ResolveMember(token, typeArguments, methodArguments) as MethodBase;
        }
        catch (ArgumentException)
        {
            try
            {
                return module.ResolveMember(token) as MethodBase;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }

    private static int OperandSize(OperandType type, byte[] il, int position) => type switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
        _ => 4,
    };
}
