using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: FpsPatcher <Assembly-CSharp.dll>");
    return 2;
}

var assemblyPath = Path.GetFullPath(args[0]);
var temporaryPath = assemblyPath + ".patched";

using var module = ModuleDefinition.ReadModule(
    assemblyPath,
    new ReaderParameters { InMemory = true, ReadWrite = false });

var showFps = module.Types.FirstOrDefault(t => t.FullName == "ShowFPS");
if (showFps is null)
{
    Console.Error.WriteLine("Could not find ShowFPS in Assembly-CSharp.dll; refusing to produce an unchanged APK.");
    return 3;
}

var awake = showFps.Methods.FirstOrDefault(m => m.Name == "Awake" && m.HasBody);
var update = showFps.Methods.FirstOrDefault(m => m.Name == "Update" && m.HasBody);
if (awake is null || update is null)
{
    Console.Error.WriteLine("ShowFPS.Awake or ShowFPS.Update is missing; refusing to patch an unknown layout.");
    return 4;
}

var coreModule = module.AssemblyReferences.FirstOrDefault(a => a.Name == "UnityEngine.CoreModule")
    ?? throw new InvalidOperationException("UnityEngine.CoreModule reference was not found.");

var componentType = new TypeReference("UnityEngine", "Component", module, coreModule);
var gameObjectType = new TypeReference("UnityEngine", "GameObject", module, coreModule);

var getGameObject = new MethodReference("get_gameObject", gameObjectType, componentType)
{
    HasThis = true,
    CallingConvention = MethodCallingConvention.Default
};

var setActive = new MethodReference("SetActive", module.TypeSystem.Void, gameObjectType)
{
    HasThis = true,
    CallingConvention = MethodCallingConvention.Default
};
setActive.Parameters.Add(new ParameterDefinition(module.TypeSystem.Boolean));

var textField = showFps.Fields.FirstOrDefault(f => f.Name == "Text");
if (textField is null)
{
    Console.Error.WriteLine("ShowFPS.Text was not found; refusing to patch an unknown overlay.");
    return 5;
}

// Hide the TextMeshPro value explicitly, then disable the ShowFPS GameObject.
// Disabling the GameObject also hides its child label/UI elements when they share
// the counter's visual container. The separate FPSBypass script is intentionally untouched.
awake.Body = new MethodBody(awake) { InitLocals = false };
var il = awake.Body.GetILProcessor();
il.Append(il.Create(OpCodes.Ldarg_0));
il.Append(il.Create(OpCodes.Ldfld, textField));
il.Append(il.Create(OpCodes.Callvirt, getGameObject));
il.Append(il.Create(OpCodes.Ldc_I4_0));
il.Append(il.Create(OpCodes.Callvirt, setActive));
il.Append(il.Create(OpCodes.Ldarg_0));
il.Append(il.Create(OpCodes.Callvirt, getGameObject));
il.Append(il.Create(OpCodes.Ldc_I4_0));
il.Append(il.Create(OpCodes.Callvirt, setActive));
il.Append(il.Create(OpCodes.Ret));

// The object is disabled from Awake; make Update a no-op as a second guard.
update.Body = new MethodBody(update) { InitLocals = false };
update.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

module.Write(temporaryPath);
File.Copy(temporaryPath, assemblyPath, overwrite: true);
File.Delete(temporaryPath);

Console.WriteLine("Patched ShowFPS: counter text and its visual GameObject are disabled.");
Console.WriteLine("FPSBypass and Application.targetFrameRate = 144 were preserved.");
return 0;
