using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text;

if (args.Length != 2 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: TypingInspector <Assembly-CSharp.dll> <output.txt>");
    return 2;
}

var assemblyPath = Path.GetFullPath(args[0]);
var outputPath = Path.GetFullPath(args[1]);
using var module = ModuleDefinition.ReadModule(assemblyPath, new ReaderParameters { InMemory = true, ReadWrite = false });
var sb = new StringBuilder();

void WriteType(TypeDefinition type)
{
    sb.AppendLine($"\n===== TYPE {type.FullName} : {type.BaseType?.FullName} =====");
    foreach (var field in type.Fields)
        sb.AppendLine($"FIELD {(field.IsStatic ? "static " : "")}{field.FieldType.FullName} {field.Name}");
    foreach (var property in type.Properties)
        sb.AppendLine($"PROPERTY {property.PropertyType.FullName} {property.Name} get={property.GetMethod?.Name} set={property.SetMethod?.Name}");
    foreach (var method in type.Methods)
    {
        sb.AppendLine($"\nMETHOD {(method.IsStatic ? "static " : "")}{method.ReturnType.FullName} {method.Name}({string.Join(", ", method.Parameters.Select(p => p.ParameterType.FullName + " " + p.Name))})");
        if (!method.HasBody) { sb.AppendLine("  [no body]"); continue; }
        foreach (var ins in method.Body.Instructions)
        {
            var operand = ins.Operand switch
            {
                null => "",
                MethodReference mr => mr.FullName,
                FieldReference fr => fr.FullName,
                TypeReference tr => tr.FullName,
                string s => "\"" + s.Replace("\n", "\\n") + "\"",
                Instruction target => "IL_" + target.Offset.ToString("X4"),
                Instruction[] targets => string.Join(", ", targets.Select(t => "IL_" + t.Offset.ToString("X4"))),
                _ => ins.Operand.ToString() ?? ""
            };
            sb.AppendLine($"  IL_{ins.Offset:X4}: {ins.OpCode,-12} {operand}");
        }
        foreach (var handler in method.Body.ExceptionHandlers)
            sb.AppendLine($"  HANDLER {handler.HandlerType} try IL_{handler.TryStart?.Offset:X4}-IL_{handler.TryEnd?.Offset:X4} handler IL_{handler.HandlerStart?.Offset:X4}-IL_{handler.HandlerEnd?.Offset:X4}");
    }
    foreach (var nested in type.NestedTypes) WriteType(nested);
}

var needles = new[] { "TypingInput", "InputCompat", "InputPrompt", "InputTypeManager", "PlayerInputController", "ClickInput" };
foreach (var type in module.Types)
    if (needles.Any(n => type.FullName.Contains(n, StringComparison.OrdinalIgnoreCase)))
        WriteType(type);

sb.AppendLine("\n===== RELEVANT ASSEMBLY REFERENCES =====");
foreach (var type in module.Types.SelectMany(Flatten))
    foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var ins in method.Body.Instructions)
            if (ins.Operand is MethodReference mr &&
                (mr.DeclaringType.FullName.Contains("InputField", StringComparison.OrdinalIgnoreCase) ||
                 mr.DeclaringType.FullName.Contains("TouchScreenKeyboard", StringComparison.OrdinalIgnoreCase) ||
                 mr.DeclaringType.FullName.Contains("Input", StringComparison.OrdinalIgnoreCase) &&
                 (mr.Name.Contains("String", StringComparison.OrdinalIgnoreCase) || mr.Name.Contains("Key", StringComparison.OrdinalIgnoreCase) || mr.Name.Contains("Text", StringComparison.OrdinalIgnoreCase))))
                sb.AppendLine($"{type.FullName}::{method.Name} -> {mr.FullName}");

static IEnumerable<TypeDefinition> Flatten(TypeDefinition t)
{
    yield return t;
    foreach (var n in t.NestedTypes)
        foreach (var child in Flatten(n)) yield return child;
}

File.WriteAllText(outputPath, sb.ToString());
Console.WriteLine($"Wrote {sb.Length} characters to {outputPath}");
return 0;
