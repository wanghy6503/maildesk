using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 以 <see cref="System.Reflection.Metadata"/> 讀取編譯後的組件，找出指定命名空間中的型別（含編譯器產生的巢狀型別，
/// 例如非同步方法的狀態機與 lambda 的閉包）對禁止的型別與成員的參考。
/// </summary>
/// <remarks>
/// 檢查的位置：基底型別、實作的介面、欄位、方法的簽章與區域變數，以及方法本體中每個以中繼資料語彙指向型別、方法或欄位的指令
/// （呼叫、取得方法指標、建立物件、<c>typeof</c>、轉型等）。泛型的型別引數一併檢查，所以 <c>GetService&lt;IMailOperations&gt;()</c>
/// 與 <c>List&lt;IMailOperations&gt;</c> 都會被找到。以反射或 <c>dynamic</c> 在執行期以名稱取得的成員不在檢查範圍內。
/// </remarks>
internal static class SideEffectReferenceScanner
{
    private static readonly Dictionary<ushort, OperandType> Operands = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(code => (ushort)code.Value, code => code.OperandType);

    /// <summary>命名空間符合 <paramref name="inScope"/> 的型別的完整名稱。</summary>
    public static IReadOnlyList<string> TypesInScope(string assemblyPath, Func<string, bool> inScope)
    {
        using FileStream stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        MetadataReader reader = pe.GetMetadataReader();
        var names = new NameProvider(reader);
        return [.. reader.TypeDefinitions.Where(handle => inScope(names.NamespaceOf(handle))).Select(names.Of)];
    }

    /// <summary>
    /// 命名空間符合 <paramref name="inScope"/> 的型別中，每一個對 <paramref name="forbidden"/> 的參考，
    /// 格式是「參考的型別: 被參考的型別或成員」。
    /// </summary>
    public static IReadOnlyList<string> Scan(string assemblyPath, Func<string, bool> inScope, ForbiddenReferences forbidden)
    {
        using FileStream stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        MetadataReader reader = pe.GetMetadataReader();
        var names = new NameProvider(reader);
        var violations = new SortedSet<string>(StringComparer.Ordinal);
        foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
        {
            if (!inScope(names.NamespaceOf(handle)))
            {
                continue;
            }

            var findings = new Findings(names.Of(handle), forbidden, violations);
            TypeDefinition type = reader.GetTypeDefinition(handle);
            if (!type.BaseType.IsNil)
            {
                findings.Types(names.Collect(() => names.OfEntity(type.BaseType)));
            }

            foreach (InterfaceImplementationHandle implementation in type.GetInterfaceImplementations())
            {
                findings.Types(names.Collect(() => names.OfEntity(reader.GetInterfaceImplementation(implementation).Interface)));
            }

            foreach (FieldDefinitionHandle field in type.GetFields())
            {
                findings.Types(names.Collect(() => reader.GetFieldDefinition(field).DecodeSignature(names, null)));
            }

            foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
            {
                MethodDefinition method = reader.GetMethodDefinition(methodHandle);
                findings.Types(names.Collect(() => method.DecodeSignature(names, null).ReturnType));
                if (method.RelativeVirtualAddress == 0)
                {
                    continue;
                }

                MethodBodyBlock body = pe.GetMethodBody(method.RelativeVirtualAddress);
                if (!body.LocalSignature.IsNil)
                {
                    findings.Types(names.Collect(() =>
                    {
                        _ = reader.GetStandaloneSignature(body.LocalSignature).DecodeLocalSignature(names, null);
                        return string.Empty;
                    }));
                }

                ScanBody(body.GetILReader(), reader, names, findings);
            }
        }

        return [.. violations];
    }

    private static void ScanBody(BlobReader il, MetadataReader reader, NameProvider names, Findings findings)
    {
        while (il.RemainingBytes > 0)
        {
            byte first = il.ReadByte();
            ushort code = first == 0xFE ? (ushort)(0xFE00 | il.ReadByte()) : first;
            switch (Operands[code])
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    il.Offset += 1;
                    break;
                case OperandType.InlineVar:
                    il.Offset += 2;
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    il.Offset += 8;
                    break;
                case OperandType.InlineSwitch:
                    int targets = il.ReadInt32();
                    il.Offset += 4 * targets;
                    break;
                case OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineTok or OperandType.InlineType:
                    Token(MetadataTokens.EntityHandle(il.ReadInt32()), reader, names, findings);
                    break;
                default:
                    il.Offset += 4;
                    break;
            }
        }
    }

    /// <summary>指令中的中繼資料語彙：型別、方法、泛型方法的具現化或欄位。</summary>
    private static void Token(EntityHandle handle, MetadataReader reader, NameProvider names, Findings findings)
    {
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification:
                findings.Types(names.Collect(() => names.OfEntity(handle)));
                break;
            case HandleKind.MethodDefinition:
                MethodDefinition method = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
                findings.Member(names.Of(method.GetDeclaringType()), reader.GetString(method.Name));
                break;
            case HandleKind.FieldDefinition:
                FieldDefinition field = reader.GetFieldDefinition((FieldDefinitionHandle)handle);
                findings.Member(names.Of(field.GetDeclaringType()), reader.GetString(field.Name));
                break;
            case HandleKind.MemberReference:
                MemberReference member = reader.GetMemberReference((MemberReferenceHandle)handle);
                string parent = string.Empty;
                findings.Types(names.Collect(() => parent = member.Parent.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification
                    ? names.OfEntity(member.Parent)
                    : string.Empty));
                findings.Member(parent, reader.GetString(member.Name));
                break;
            case HandleKind.MethodSpecification:
                MethodSpecification specification = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
                findings.Types(names.Collect(() =>
                {
                    _ = specification.DecodeSignature(names, null);
                    return string.Empty;
                }));
                Token(specification.Method, reader, names, findings);
                break;
        }
    }

    /// <summary>一個型別的檢查結果：找到禁止的型別或成員時記下違規。</summary>
    private sealed class Findings(string owner, ForbiddenReferences forbidden, SortedSet<string> violations)
    {
        public void Types(IEnumerable<string> types)
        {
            foreach (string type in types.Where(forbidden.Types.Contains))
            {
                violations.Add($"{owner}: {type}");
            }
        }

        public void Member(string type, string member)
        {
            if (forbidden.Types.Contains(type) || (forbidden.Members.TryGetValue(type, out HashSet<string>? names) && names.Contains(member)))
            {
                violations.Add($"{owner}: {type}.{member}");
            }
        }
    }

    /// <summary>
    /// 型別名稱的解碼：每次 <see cref="Collect"/> 期間，簽章與型別規格中出現的每個具名型別（包含泛型的型別引數）都被收集起來。
    /// 泛型的具現化以泛型定義的名稱表示，所以成員的擁有者比對的是定義。
    /// </summary>
    private sealed class NameProvider(MetadataReader reader) : ISignatureTypeProvider<string, object?>
    {
        private readonly List<string> _collected = [];

        public string NamespaceOf(TypeDefinitionHandle handle)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            TypeDefinitionHandle declaring = type.GetDeclaringType();
            return declaring.IsNil ? reader.GetString(type.Namespace) : NamespaceOf(declaring);
        }

        public string Of(TypeDefinitionHandle handle)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            TypeDefinitionHandle declaring = type.GetDeclaringType();
            string name = reader.GetString(type.Name);
            if (!declaring.IsNil)
            {
                return Of(declaring) + "+" + name;
            }

            string ns = reader.GetString(type.Namespace);
            return ns.Length == 0 ? name : ns + "." + name;
        }

        /// <summary>執行 <paramref name="decode"/>，傳回這段期間收集到的所有型別名稱。</summary>
        public List<string> Collect(Func<string> decode)
        {
            _collected.Clear();
            _ = decode();
            return [.. _collected];
        }

        public string OfEntity(EntityHandle handle) => handle.Kind switch
        {
            HandleKind.TypeDefinition => GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0),
            HandleKind.TypeReference => GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0),
            HandleKind.TypeSpecification => GetTypeFromSpecification(reader, null, (TypeSpecificationHandle)handle, 0),
            _ => string.Empty,
        };

        public string GetTypeFromDefinition(MetadataReader metadata, TypeDefinitionHandle handle, byte rawTypeKind) => Seen(Of(handle));

        public string GetTypeFromReference(MetadataReader metadata, TypeReferenceHandle handle, byte rawTypeKind) => Seen(OfReference(handle));

        public string GetTypeFromSpecification(MetadataReader metadata, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[,]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPinnedType(string elementType) => elementType;

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType;

        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;

        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;

        public string GetFunctionPointerType(MethodSignature<string> signature) => "method*";

        private string Seen(string name)
        {
            _collected.Add(name);
            return name;
        }

        private string OfReference(TypeReferenceHandle handle)
        {
            TypeReference type = reader.GetTypeReference(handle);
            string name = reader.GetString(type.Name);
            if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            {
                return OfReference((TypeReferenceHandle)type.ResolutionScope) + "+" + name;
            }

            string ns = reader.GetString(type.Namespace);
            return ns.Length == 0 ? name : ns + "." + name;
        }
    }
}
