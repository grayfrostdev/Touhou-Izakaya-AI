using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace AssemblyInspector;

// 오프라인 .NET 어셈블리 메타데이터(특히 Il2CppInterop DLL)를 안전하게 조회하는 CLI 도구 진입점
internal static class Program
{
    // 명령행 인자를 파싱하여 summary, find, inspect 모드를 실행한다.
    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            printUsage();
            return 1;
        }

        string mode = args[0].ToLowerInvariant();
        string dllPath = args[1];

        if (!File.Exists(dllPath))
        {
            Console.Error.WriteLine($"DLL 파일을 찾을 수 없습니다: {dllPath}");
            return 1;
        }

        using FileStream stream = File.OpenRead(dllPath);
        using PEReader peReader = new PEReader(stream);
        if (!peReader.HasMetadata)
        {
            Console.Error.WriteLine("메타데이터가 없는 파일입니다.");
            return 1;
        }

        MetadataReader reader = peReader.GetMetadataReader();

        switch (mode)
        {
            case "summary":
                runSummary(reader);
                return 0;

            case "find":
                if (args.Length < 3)
                {
                    Console.Error.WriteLine("검색 키워드를 하나 이상 입력하세요.");
                    return 1;
                }
                runFind(reader, args.Skip(2).ToArray());
                return 0;

            case "inspect":
                if (args.Length < 3)
                {
                    Console.Error.WriteLine("조회할 타입명을 입력하세요.");
                    return 1;
                }
                runInspect(reader, args[2]);
                return 0;

            default:
                printUsage();
                return 1;
        }
    }

    // 사용법을 표준 출력에 안내한다.
    private static void printUsage()
    {
        Console.WriteLine("사용법:");
        Console.WriteLine("  AssemblyInspector summary <dllPath>");
        Console.WriteLine("  AssemblyInspector find <dllPath> <keyword1> [keyword2 ...]");
        Console.WriteLine("  AssemblyInspector inspect <dllPath> <fullTypeNameOrExactName>");
    }

    // 어셈블리 내 네임스페이스별 타입 개수를 집계해 내림차순으로 출력한다.
    private static void runSummary(MetadataReader reader)
    {
        Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int totalTypes = 0;

        foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
        {
            TypeDefinition typeDef = reader.GetTypeDefinition(handle);
            string typeName = reader.GetString(typeDef.Name);
            if (isCompilerGeneratedType(typeName))
            {
                continue;
            }

            totalTypes++;
            string ns = getRootNamespace(reader, typeDef);
            string key = string.IsNullOrEmpty(ns) ? "(전역)" : ns;
            counts[key] = counts.TryGetValue(key, out int prev) ? prev + 1 : 1;
        }

        Console.WriteLine($"총 유효 타입 수: {totalTypes}");
        foreach (KeyValuePair<string, int> pair in counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key))
        {
            Console.WriteLine($"{pair.Value,6}  {pair.Key}");
        }
    }

    // 지정된 키워드 중 하나라도 포함하는 타입의 전체 이름을 검색해 출력한다.
    private static void runFind(MetadataReader reader, string[] keywords)
    {
        List<string> matched = new List<string>();

        foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
        {
            TypeDefinition typeDef = reader.GetTypeDefinition(handle);
            string rawName = reader.GetString(typeDef.Name);
            if (isCompilerGeneratedType(rawName))
            {
                continue;
            }

            string fullName = getFullTypeName(reader, handle, 0);
            foreach (string kw in keywords)
            {
                if (fullName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    matched.Add(fullName);
                    break;
                }
            }
        }

        matched.Sort(StringComparer.Ordinal);
        Console.WriteLine($"검색 결과: {matched.Count}건");
        foreach (string item in matched)
        {
            Console.WriteLine(item);
        }
    }

    // 지정한 타입(전체 이름 완전 일치 우선, 없으면 짧은 이름 일치)의 상속, 필드, 프로퍼티, 메서드를 출력한다.
    private static void runInspect(MetadataReader reader, string targetName)
    {
        List<TypeDefinitionHandle> exactMatches = new List<TypeDefinitionHandle>();
        List<TypeDefinitionHandle> shortMatches = new List<TypeDefinitionHandle>();

        foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
        {
            TypeDefinition typeDef = reader.GetTypeDefinition(handle);
            string fullName = getFullTypeName(reader, handle, 0);
            string shortName = reader.GetString(typeDef.Name);

            if (string.Equals(fullName, targetName, StringComparison.OrdinalIgnoreCase))
            {
                exactMatches.Add(handle);
            }
            else if (string.Equals(shortName, targetName, StringComparison.OrdinalIgnoreCase) ||
                     fullName.EndsWith("." + targetName, StringComparison.OrdinalIgnoreCase) ||
                     fullName.EndsWith("+" + targetName, StringComparison.OrdinalIgnoreCase))
            {
                shortMatches.Add(handle);
            }
        }

        List<TypeDefinitionHandle> targets = exactMatches.Count > 0 ? exactMatches : shortMatches;
        if (targets.Count == 0)
        {
            Console.WriteLine($"일치하는 타입을 찾지 못했습니다: {targetName}");
            return;
        }

        SimpleSignatureTypeProvider sigProvider = new SimpleSignatureTypeProvider();

        foreach (TypeDefinitionHandle handle in targets)
        {
            printTypeDetail(reader, handle, sigProvider);
            Console.WriteLine();
        }
    }

    // 단일 타입 정의의 상세 메타데이터(베이스 타입, 인터페이스, 필드, 프로퍼티, 메서드)를 포맷하여 출력한다.
    private static void printTypeDetail(MetadataReader reader, TypeDefinitionHandle handle, SimpleSignatureTypeProvider sigProvider)
    {
        TypeDefinition typeDef = reader.GetTypeDefinition(handle);
        string fullName = getFullTypeName(reader, handle, 0);
        string kind = (typeDef.Attributes & TypeAttributes.Interface) != 0 ? "interface"
            : isEnumType(reader, typeDef) ? "enum"
            : isValueType(reader, typeDef) ? "struct"
            : "class";

        string baseType = typeDef.BaseType.IsNil ? "-" : getEntityName(reader, typeDef.BaseType, sigProvider);
        Console.WriteLine($"=== [{kind}] {fullName} : {baseType} ===");

        List<string> interfaces = new List<string>();
        foreach (InterfaceImplementationHandle ifaceHandle in typeDef.GetInterfaceImplementations())
        {
            InterfaceImplementation iface = reader.GetInterfaceImplementation(ifaceHandle);
            interfaces.Add(getEntityName(reader, iface.Interface, sigProvider));
        }
        if (interfaces.Count > 0)
        {
            Console.WriteLine($"  Interfaces: {string.Join(", ", interfaces)}");
        }

        Console.WriteLine("  [Fields]");
        int fieldCount = 0;
        foreach (FieldDefinitionHandle fieldHandle in typeDef.GetFields())
        {
            FieldDefinition field = reader.GetFieldDefinition(fieldHandle);
            string fieldName = reader.GetString(field.Name);
            if (isInternalInteropField(fieldName))
            {
                continue;
            }

            string fieldType = safeDecodeFieldType(reader, field, sigProvider);
            string staticTag = (field.Attributes & FieldAttributes.Static) != 0 ? "static " : "";
            string literalInfo = readConstantInfo(reader, field.GetDefaultValue());
            Console.WriteLine($"    {staticTag}{fieldType} {fieldName}{literalInfo}");
            fieldCount++;
        }
        if (fieldCount == 0)
        {
            Console.WriteLine("    (표시할 필드 없음)");
        }

        Console.WriteLine("  [Properties]");
        int propCount = 0;
        foreach (PropertyDefinitionHandle propHandle in typeDef.GetProperties())
        {
            PropertyDefinition prop = reader.GetPropertyDefinition(propHandle);
            string propName = reader.GetString(prop.Name);
            string propType = safeDecodePropertyType(reader, prop, sigProvider);
            PropertyAccessors accessors = prop.GetAccessors();
            string rw = (accessors.Getter.IsNil ? "" : "get;") + (accessors.Setter.IsNil ? "" : "set;");
            Console.WriteLine($"    {propType} {propName} {{ {rw} }}");
            propCount++;
        }
        if (propCount == 0)
        {
            Console.WriteLine("    (프로퍼티 없음)");
        }

        Console.WriteLine("  [Methods]");
        int methodCount = 0;
        foreach (MethodDefinitionHandle methodHandle in typeDef.GetMethods())
        {
            MethodDefinition method = reader.GetMethodDefinition(methodHandle);
            string methodName = reader.GetString(method.Name);
            if (methodName.StartsWith("get_", StringComparison.Ordinal) ||
                methodName.StartsWith("set_", StringComparison.Ordinal) ||
                methodName.Equals(".cctor", StringComparison.Ordinal))
            {
                continue;
            }

            string staticTag = (method.Attributes & MethodAttributes.Static) != 0 ? "static " : "";
            string sigText = safeDecodeMethodSignature(reader, method, methodName, sigProvider);
            Console.WriteLine($"    {staticTag}{sigText}");
            methodCount++;
        }
        if (methodCount == 0)
        {
            Console.WriteLine("    (메서드 없음)");
        }
    }

    // Il2CppInterop이 자동 생성하는 네이티브 포인터/메타데이터 필드를 필터링한다.
    private static bool isInternalInteropField(string fieldName)
    {
        return fieldName.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal) ||
               fieldName.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal);
    }

    // 컴파일러가 생성한 상태 머신·익명 타입 여부를 판별한다.
    private static bool isCompilerGeneratedType(string typeName)
    {
        return typeName.StartsWith("<", StringComparison.Ordinal) ||
               typeName.StartsWith("__", StringComparison.Ordinal);
    }

    // 중첩 타입인 경우 상위 선언 타입을 따라 올라가 최상위 네임스페이스를 구한다.
    private static string getRootNamespace(MetadataReader reader, TypeDefinition typeDef)
    {
        TypeDefinition current = typeDef;
        int guard = 0;
        while (current.IsNested && guard < 16)
        {
            TypeDefinitionHandle parentHandle = current.GetDeclaringType();
            if (parentHandle.IsNil)
            {
                break;
            }
            current = reader.GetTypeDefinition(parentHandle);
            guard++;
        }
        return reader.GetString(current.Namespace);
    }

    // 중첩 타입 경로(+)와 네임스페이스(.)를 포함한 전체 타입 이름을 반환한다.
    internal static string getFullTypeName(MetadataReader reader, TypeDefinitionHandle handle, int depth)
    {
        if (handle.IsNil || depth > 16)
        {
            return "?";
        }

        TypeDefinition typeDef = reader.GetTypeDefinition(handle);
        string name = reader.GetString(typeDef.Name);
        if (typeDef.IsNested)
        {
            TypeDefinitionHandle declaring = typeDef.GetDeclaringType();
            if (!declaring.IsNil)
            {
                return getFullTypeName(reader, declaring, depth + 1) + "+" + name;
            }
        }

        string ns = reader.GetString(typeDef.Namespace);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    // 열거형(System.Enum 상속) 여부를 판별한다.
    private static bool isEnumType(MetadataReader reader, TypeDefinition typeDef)
    {
        return !typeDef.BaseType.IsNil && getEntityNameRaw(reader, typeDef.BaseType) == "System.Enum";
    }

    // 구조체(System.ValueType 상속) 여부를 판별한다.
    private static bool isValueType(MetadataReader reader, TypeDefinition typeDef)
    {
        return !typeDef.BaseType.IsNil && getEntityNameRaw(reader, typeDef.BaseType) == "System.ValueType";
    }

    // EntityHandle(TypeDefinition, TypeReference, TypeSpecification)에서 타입 이름을 추출한다.
    internal static string getEntityName(MetadataReader reader, EntityHandle handle, SimpleSignatureTypeProvider sigProvider)
    {
        try
        {
            if (handle.Kind == HandleKind.TypeSpecification)
            {
                TypeSpecification spec = reader.GetTypeSpecification((TypeSpecificationHandle)handle);
                return spec.DecodeSignature(sigProvider, null);
            }
            return getEntityNameRaw(reader, handle);
        }
        catch
        {
            return "?";
        }
    }

    // TypeDefinition 또는 TypeReference 핸들에서 전체 타입명을 읽는다.
    internal static string getEntityNameRaw(MetadataReader reader, EntityHandle handle)
    {
        if (handle.IsNil)
        {
            return "";
        }

        if (handle.Kind == HandleKind.TypeDefinition)
        {
            return getFullTypeName(reader, (TypeDefinitionHandle)handle, 0);
        }

        if (handle.Kind == HandleKind.TypeReference)
        {
            TypeReference typeRef = reader.GetTypeReference((TypeReferenceHandle)handle);
            string name = reader.GetString(typeRef.Name);
            if (typeRef.ResolutionScope.Kind == HandleKind.TypeReference)
            {
                return getEntityNameRaw(reader, typeRef.ResolutionScope) + "+" + name;
            }
            string ns = reader.GetString(typeRef.Namespace);
            return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
        }

        return handle.Kind.ToString();
    }

    // 필드 타입 시그니처를 안전하게 디코딩한다.
    private static string safeDecodeFieldType(MetadataReader reader, FieldDefinition field, SimpleSignatureTypeProvider sigProvider)
    {
        try
        {
            return field.DecodeSignature(sigProvider, null);
        }
        catch
        {
            return "?";
        }
    }

    // 프로퍼티 타입 시그니처를 안전하게 디코딩한다.
    private static string safeDecodePropertyType(MetadataReader reader, PropertyDefinition prop, SimpleSignatureTypeProvider sigProvider)
    {
        try
        {
            MethodSignature<string> sig = prop.DecodeSignature(sigProvider, null);
            return sig.ReturnType;
        }
        catch
        {
            return "?";
        }
    }

    // 메서드 리턴 타입 및 파라미터 목록(이름 포함) 시그니처를 안전하게 조합한다.
    private static string safeDecodeMethodSignature(MetadataReader reader, MethodDefinition method, string methodName, SimpleSignatureTypeProvider sigProvider)
    {
        try
        {
            MethodSignature<string> sig = method.DecodeSignature(sigProvider, null);
            Dictionary<int, string> paramNames = new Dictionary<int, string>();
            foreach (ParameterHandle pHandle in method.GetParameters())
            {
                Parameter p = reader.GetParameter(pHandle);
                if (p.SequenceNumber > 0)
                {
                    paramNames[p.SequenceNumber] = reader.GetString(p.Name);
                }
            }

            List<string> parts = new List<string>(sig.ParameterTypes.Length);
            for (int i = 0; i < sig.ParameterTypes.Length; i++)
            {
                string pType = sig.ParameterTypes[i];
                string pName = paramNames.TryGetValue(i + 1, out string? found) && !string.IsNullOrEmpty(found)
                    ? found
                    : $"arg{i}";
                parts.Add($"{pType} {pName}");
            }

            string genericSuffix = sig.GenericParameterCount > 0 ? $"<T{sig.GenericParameterCount}>" : "";
            return $"{sig.ReturnType} {methodName}{genericSuffix}({string.Join(", ", parts)})";
        }
        catch
        {
            return $"? {methodName}(...)";
        }
    }

    // 상수 또는 열거형 멤버의 기본값을 읽어 문자열로 포맷한다.
    private static string readConstantInfo(MetadataReader reader, ConstantHandle constHandle)
    {
        if (constHandle.IsNil)
        {
            return "";
        }

        try
        {
            Constant constant = reader.GetConstant(constHandle);
            BlobReader blob = reader.GetBlobReader(constant.Value);
            object? val = constant.TypeCode switch
            {
                ConstantTypeCode.Boolean => blob.ReadBoolean(),
                ConstantTypeCode.Char => blob.ReadChar(),
                ConstantTypeCode.SByte => blob.ReadSByte(),
                ConstantTypeCode.Byte => blob.ReadByte(),
                ConstantTypeCode.Int16 => blob.ReadInt16(),
                ConstantTypeCode.UInt16 => blob.ReadUInt16(),
                ConstantTypeCode.Int32 => blob.ReadInt32(),
                ConstantTypeCode.UInt32 => blob.ReadUInt32(),
                ConstantTypeCode.Int64 => blob.ReadInt64(),
                ConstantTypeCode.UInt64 => blob.ReadUInt64(),
                ConstantTypeCode.Single => blob.ReadSingle(),
                ConstantTypeCode.Double => blob.ReadDouble(),
                ConstantTypeCode.String => $"\"{blob.ReadUTF16(blob.Length)}\"",
                ConstantTypeCode.NullReference => "null",
                _ => null
            };
            return val is null ? "" : $" = {val}";
        }
        catch
        {
            return "";
        }
    }
}

// System.Reflection.Metadata의 타입 시그니처 디코딩을 사람이 읽기 쉬운 C# 스타일 문자열로 변환하는 프로바이더
internal sealed class SimpleSignatureTypeProvider : ISignatureTypeProvider<string, object?>
{
    public string GetPrimitiveType(PrimitiveTypeCode typeCode)
    {
        return typeCode switch
        {
            PrimitiveTypeCode.Void => "void",
            PrimitiveTypeCode.Boolean => "bool",
            PrimitiveTypeCode.Char => "char",
            PrimitiveTypeCode.SByte => "sbyte",
            PrimitiveTypeCode.Byte => "byte",
            PrimitiveTypeCode.Int16 => "short",
            PrimitiveTypeCode.UInt16 => "ushort",
            PrimitiveTypeCode.Int32 => "int",
            PrimitiveTypeCode.UInt32 => "uint",
            PrimitiveTypeCode.Int64 => "long",
            PrimitiveTypeCode.UInt64 => "ulong",
            PrimitiveTypeCode.Single => "float",
            PrimitiveTypeCode.Double => "double",
            PrimitiveTypeCode.String => "string",
            PrimitiveTypeCode.Object => "object",
            PrimitiveTypeCode.IntPtr => "IntPtr",
            PrimitiveTypeCode.UIntPtr => "UIntPtr",
            PrimitiveTypeCode.TypedReference => "TypedReference",
            _ => typeCode.ToString()
        };
    }

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        return shortenCommonNamespace(Program.getFullTypeName(reader, handle, 0));
    }

    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        return shortenCommonNamespace(Program.getEntityNameRaw(reader, handle));
    }

    public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
    {
        TypeSpecification spec = reader.GetTypeSpecification(handle);
        return spec.DecodeSignature(this, genericContext);
    }

    public string GetSZArrayType(string elementType)
    {
        return $"{elementType}[]";
    }

    public string GetArrayType(string elementType, ArrayShape shape)
    {
        string commas = shape.Rank > 1 ? new string(',', shape.Rank - 1) : "";
        return $"{elementType}[{commas}]";
    }

    public string GetByReferenceType(string elementType)
    {
        return $"ref {elementType}";
    }

    public string GetPointerType(string elementType)
    {
        return $"{elementType}*";
    }

    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments)
    {
        int backtickIndex = genericType.IndexOf('`');
        string cleanBase = backtickIndex >= 0 ? genericType.Substring(0, backtickIndex) : genericType;
        return $"{cleanBase}<{string.Join(", ", typeArguments)}>";
    }

    public string GetGenericMethodParameter(object? genericContext, int index)
    {
        return $"TM{index}";
    }

    public string GetGenericTypeParameter(object? genericContext, int index)
    {
        return $"T{index}";
    }

    public string GetFunctionPointerType(MethodSignature<string> signature)
    {
        return $"delegate*<{string.Join(", ", signature.ParameterTypes.Add(signature.ReturnType))}>";
    }

    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired)
    {
        return unmodifiedType;
    }

    public string GetPinnedType(string elementType)
    {
        return elementType;
    }

    // 출력 가독성을 위해 자주 등장하는 System/Il2CppSystem 접두사를 간결하게 정리한다.
    private static string shortenCommonNamespace(string fullName)
    {
        if (fullName.StartsWith("System.Collections.Generic.", StringComparison.Ordinal))
        {
            return fullName.Substring("System.Collections.Generic.".Length);
        }
        if (fullName.StartsWith("Il2CppSystem.Collections.Generic.", StringComparison.Ordinal))
        {
            return fullName.Substring("Il2CppSystem.Collections.Generic.".Length);
        }
        if (fullName.StartsWith("System.", StringComparison.Ordinal) && fullName.IndexOf('.', 7) < 0)
        {
            return fullName.Substring("System.".Length);
        }
        return fullName;
    }
}
