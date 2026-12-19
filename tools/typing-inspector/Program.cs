using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text;

if (args.Length != 2 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: GameFlowInspector <Assembly-CSharp.dll> <output.txt>");
    return 2;
}

var assemblyPath = Path.GetFullPath(args[0]);
var outputPath = Path.GetFullPath(args[1]);
using var module = ModuleDefinition.ReadModule(assemblyPath, new ReaderParameters { InMemory = true, ReadWrite = false });
var sb = new StringBuilder();
var selected = new HashSet<TypeDefinition>();

static IEnumerable<TypeDefinition> Flatten(TypeDefinition type)
{
    yield return type;
    foreach (var nested in type.NestedTypes)
        foreach (var child in Flatten(nested))
            yield return child;
}

var allTypes = module.Types.SelectMany(Flatten).ToList();
var keyWords = new[] { "quit", "exit", "resume", "pause", "confirm", "cancel", "dialog", "popup", "playerinputcontroller", "inputcompat", "virtualcontrol", "touchbutton", "joystick" };
var keyMethods = new[] { "quit", "exit", "resume", "pause", "confirm", "cancel", "close", "back", "yes", "no", "continue" };

foreach (var type in allTypes)
{
    bool typeMatch = keyWords.Any(word => type.FullName.Contains(word, StringComparison.OrdinalIgnoreCase));
    bool methodMatch = type.Methods.Any(method => keyMethods.Any(word => method.Name.Contains(word, StringComparison.OrdinalIgnoreCase)));
    bool stringMatch = type.Methods.Any(method => method.HasBody && method.Body.Instructions.Any(instruction =>
        instruction.OpCode == OpCodes.Ldstr &&
        instruction.Operand is string value &&
        keyWords.Any(word => value.Contains(word, StringComparison.OrdinalIgnoreCase))));
    if (typeMatch || methodMatch || stringMatch)
        selected.Add(type);
}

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
        foreach (var instruction in method.Body.Instructions)
        {
            var operand = instruction.Operand switch
            {
                null => "",
                MethodReference mr => mr.FullName,
                FieldReference fr => fr.FullName,
                TypeReference tr => tr.FullName,
                string value => "\"" + value.Replace("\n", "\\n") + "\"",
                Instruction target => "IL_" + target.Offset.ToString("X4"),
                Instruction[] targets => string.Join(", ", targets.Select(t => "IL_" + t.Offset.ToString("X4"))),
                _ => instruction.Operand.ToString() ?? ""
            };
            sb.AppendLine($"  IL_{instruction.Offset:X4}: {instruction.OpCode,-12} {operand}");
        }
        foreach (var handler in method.Body.ExceptionHandlers)
            sb.AppendLine($"  HANDLER {handler.HandlerType} try IL_{handler.TryStart?.Offset:X4}-IL_{handler.TryEnd?.Offset:X4} handler IL_{handler.HandlerStart?.Offset:X4}-IL_{handler.HandlerEnd?.Offset:X4}");
    }
}

foreach (var type in selected.OrderBy(t => t.FullName, StringComparer.Ordinal))
    WriteType(type);

sb.AppendLine("\n===== ALL CALLERS OF QUIT / EXIT / RESUME / CANCEL / CONFIRM METHODS =====");
foreach (var type in allTypes)
{
    foreach (var method in type.Methods.Where(m => m.HasBody))
    {
        foreach (var instruction in method.Body.Instructions)
        {
            if (instruction.Operand is MethodReference reference &&
                keyMethods.Any(word => reference.Name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                sb.AppendLine($"{type.FullName}::{method.Name} IL_{instruction.Offset:X4} -> {reference.FullName}");
            }
        }
    }
}

sb.AppendLine("\n===== RELEVANT GAME STRINGS =====");
foreach (var type in allTypes)
{
    foreach (var method in type.Methods.Where(m => m.HasBody))
    {
        foreach (var instruction in method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr && i.Operand is string))
        {
            var value = (string)instruction.Operand;
            if (keyWords.Any(word => value.Contains(word, StringComparison.OrdinalIgnoreCase)) ||
                value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("no", StringComparison.OrdinalIgnoreCase))
                sb.AppendLine($"{type.FullName}::{method.Name}: {value}");
        }
    }
}

File.WriteAllText(outputPath, sb.ToString());
Console.WriteLine($"Inspected {allTypes.Count} types; selected {selected.Count}; wrote {sb.Length} characters.");
return 0;
