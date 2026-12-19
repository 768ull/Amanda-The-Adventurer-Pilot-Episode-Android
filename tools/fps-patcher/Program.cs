using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 2 || !File.Exists(args[0]) || !File.Exists(args[1]))
{
    Console.Error.WriteLine("Usage: FpsPatcher <Assembly-CSharp.dll> <Amanda.KeyboardCompatibility.dll>");
    return 2;
}

var assemblyPath = Path.GetFullPath(args[0]);
var compatibilityPath = Path.GetFullPath(args[1]);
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

var showFpsAwake = showFps.Methods.FirstOrDefault(m => m.Name == "Awake" && m.HasBody);
var showFpsUpdate = showFps.Methods.FirstOrDefault(m => m.Name == "Update" && m.HasBody);
if (showFpsAwake is null || showFpsUpdate is null)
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
// FPSBypass remains untouched, preserving the 144 FPS cap.
showFpsAwake.Body = new MethodBody(showFpsAwake) { InitLocals = false };
var fpsIl = showFpsAwake.Body.GetILProcessor();
fpsIl.Append(fpsIl.Create(OpCodes.Ldarg_0));
fpsIl.Append(fpsIl.Create(OpCodes.Ldfld, textField));
fpsIl.Append(fpsIl.Create(OpCodes.Callvirt, getGameObject));
fpsIl.Append(fpsIl.Create(OpCodes.Ldc_I4_0));
fpsIl.Append(fpsIl.Create(OpCodes.Callvirt, setActive));
fpsIl.Append(fpsIl.Create(OpCodes.Ldarg_0));
fpsIl.Append(fpsIl.Create(OpCodes.Callvirt, getGameObject));
fpsIl.Append(fpsIl.Create(OpCodes.Ldc_I4_0));
fpsIl.Append(fpsIl.Create(OpCodes.Callvirt, setActive));
fpsIl.Append(fpsIl.Create(OpCodes.Ret));

showFpsUpdate.Body = new MethodBody(showFpsUpdate) { InitLocals = false };
showFpsUpdate.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

// Unity 6's Android TMP input can lose focus with a physical keyboard attached.
// TypingInput.Update previously selected and reactivated the field and rewrote the
// caret on every rendered frame. Delegate it to the compatibility helper instead.
var typingInput = module.Types.FirstOrDefault(t => t.FullName == "TypingInput");
if (typingInput is null)
{
    Console.Error.WriteLine("TypingInput was not found; refusing to ship a build without the keyboard fix.");
    return 6;
}

var typingUpdate = typingInput.Methods.FirstOrDefault(m => m.Name == "Update" && m.HasBody);
var awaitingInputGetter = typingInput.Methods.FirstOrDefault(m => m.Name == "get_AwaitingInput" && m.HasBody);
var inputField = typingInput.Fields.FirstOrDefault(f => f.Name == "inputField");
if (typingUpdate is null || awaitingInputGetter is null || inputField is null)
{
    Console.Error.WriteLine("TypingInput.Update, get_AwaitingInput, or inputField is missing; refusing to patch an unknown layout.");
    return 7;
}

var tmpModule = module.AssemblyReferences.FirstOrDefault(a => a.Name == "Unity.TextMeshPro")
    ?? throw new InvalidOperationException("Unity.TextMeshPro reference was not found.");
var compatibilityName = new AssemblyNameReference("Amanda.KeyboardCompatibility", new Version(1, 0, 0, 0));
var existingCompatibility = module.AssemblyReferences.FirstOrDefault(a => a.Name == compatibilityName.Name);
if (existingCompatibility is not null)
{
    compatibilityName = existingCompatibility;
}
else
{
    module.AssemblyReferences.Add(compatibilityName);
}

var compatibilityType = new TypeReference(
    "Amanda.AndroidCompatibility",
    "KeyboardCompatibility",
    module,
    compatibilityName);

var tmpInputFieldType = new TypeReference("TMPro", "TMP_InputField", module, tmpModule);
var refreshMethod = new MethodReference("Refresh", module.TypeSystem.Void, compatibilityType)
{
    HasThis = false,
    CallingConvention = MethodCallingConvention.Default
};
refreshMethod.Parameters.Add(new ParameterDefinition(tmpInputFieldType));

typingUpdate.Body = new MethodBody(typingUpdate) { InitLocals = false };
var typingIl = typingUpdate.Body.GetILProcessor();
var returnInstruction = typingIl.Create(OpCodes.Ret);
typingIl.Append(typingIl.Create(OpCodes.Ldarg_0));
typingIl.Append(typingIl.Create(OpCodes.Call, awaitingInputGetter));
typingIl.Append(typingIl.Create(OpCodes.Brfalse, returnInstruction));
typingIl.Append(typingIl.Create(OpCodes.Ldarg_0));
typingIl.Append(typingIl.Create(OpCodes.Ldfld, inputField));
typingIl.Append(typingIl.Create(OpCodes.Call, refreshMethod));
typingIl.Append(returnInstruction);

// The quit confirmation in the original game exposes a close method, but the
// built Android dialog has no reliable serialized OnClick binding for its No
// button. Add a click handler to the dialog's visible No/Cancel button each time
// it opens. The handler hides only this dialog, not the pause menu or the game.
var confirmationWindow = module.Types.FirstOrDefault(t => t.FullName == "ConfirmationWindow");
var openConfirmation = confirmationWindow?.Methods.FirstOrDefault(m => m.Name == "OpenConfirmationWindow" && m.HasBody);
if (confirmationWindow is null || openConfirmation is null)
{
    Console.Error.WriteLine("ConfirmationWindow.OpenConfirmationWindow was not found; refusing to ship without the No-button fix.");
    return 8;
}

var bindNoButton = new MethodReference(
    "BindNoButton",
    module.TypeSystem.Void,
    new TypeReference("Amanda.AndroidCompatibility", "QuitConfirmationCompatibility", module, compatibilityName))
{
    HasThis = false,
    CallingConvention = MethodCallingConvention.Default
};
bindNoButton.Parameters.Add(new ParameterDefinition(componentType));

var confirmationIl = openConfirmation.Body.GetILProcessor();
var confirmationReturn = openConfirmation.Body.Instructions.LastOrDefault(i => i.OpCode == OpCodes.Ret);
if (confirmationReturn is null)
{
    Console.Error.WriteLine("ConfirmationWindow.OpenConfirmationWindow has no return instruction; refusing unsafe patch.");
    return 9;
}
confirmationIl.InsertBefore(confirmationReturn, confirmationIl.Create(OpCodes.Ldarg_0));
confirmationIl.InsertBefore(confirmationReturn, confirmationIl.Create(OpCodes.Call, bindNoButton));

module.Write(temporaryPath);
File.Copy(temporaryPath, assemblyPath, overwrite: true);
File.Delete(temporaryPath);

Console.WriteLine("Patched ShowFPS: the visual FPS overlay is disabled; FPSBypass is preserved.");
Console.WriteLine("Patched TypingInput.Update: TMP focus is restored only when lost, not every frame.");
Console.WriteLine("Added Android physical-keyboard detection and focus-stability compatibility.");
Console.WriteLine("Patched ConfirmationWindow.OpenConfirmationWindow to ensure No closes only the quit dialog.");
return 0;
