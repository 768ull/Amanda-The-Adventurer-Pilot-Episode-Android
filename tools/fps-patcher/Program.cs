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

// Keep MenuManager.Update's original Pause action handling untouched.
// The game itself toggles PauseGame(true/false), while the separate compatibility
// helper disables only the virtual gameplay controls inside PauseGame.
// The original ConfirmationWindow displays the message and stores its Yes action,
// but this APK's No visual does not have a working serialized click binding.
// Add the game's own CloseConfirmationWindowButton method to the actual No control
// every time the confirmation dialog opens. The Yes/Application.Quit path is untouched.
var confirmationWindowType = module.Types.FirstOrDefault(t => t.FullName == "ConfirmationWindow");
var openConfirmationWindow = confirmationWindowType?.Methods.FirstOrDefault(
    m => m.Name == "OpenConfirmationWindow" && m.HasBody);
if (confirmationWindowType is null || openConfirmationWindow is null)
{
    Console.Error.WriteLine("ConfirmationWindow.OpenConfirmationWindow was not found; refusing to patch a missing quit dialog.");
    return 10;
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

var openConfirmationIl = openConfirmationWindow.Body.GetILProcessor();
var openConfirmationReturn = openConfirmationWindow.Body.Instructions.LastOrDefault(i => i.OpCode == OpCodes.Ret);
if (openConfirmationReturn is null)
{
    Console.Error.WriteLine("ConfirmationWindow.OpenConfirmationWindow has no return; refusing to patch an unknown method.");
    return 11;
}
openConfirmationIl.InsertBefore(openConfirmationReturn, openConfirmationIl.Create(OpCodes.Ldarg_0));
openConfirmationIl.InsertBefore(openConfirmationReturn, openConfirmationIl.Create(OpCodes.Call, bindNoButton));

// Keep the game's virtual controls visible but disable only their input components
// for the duration of the pause menu. The helper restores each component's
// previous enabled state when ResumeButton calls PauseGame(false).
var pauseCompatibilityType = new TypeReference(
    "Amanda.AndroidCompatibility",
    "PausedVirtualControlsCompatibility",
    module,
    compatibilityName);
var setVirtualControlsPaused = new MethodReference(
    "SetPaused",
    module.TypeSystem.Void,
    pauseCompatibilityType)
{
    HasThis = false,
    CallingConvention = MethodCallingConvention.Default
};
setVirtualControlsPaused.Parameters.Add(new ParameterDefinition(module.TypeSystem.Boolean));

var menuManager = module.Types.FirstOrDefault(t => t.FullName == "MenuManager");
if (menuManager is null)
{
    Console.Error.WriteLine("MenuManager was not found; refusing to patch pause controls.");
    return 12;
}
var pauseGame = menuManager.Methods.FirstOrDefault(m => m.Name == "PauseGame" && m.HasBody);
if (pauseGame is null || pauseGame.Body.Instructions.Count == 0)
{
    Console.Error.WriteLine("MenuManager.PauseGame was not found; refusing to patch pause controls.");
    return 10;
}
var pauseGameIl = pauseGame.Body.GetILProcessor();
var firstPauseInstruction = pauseGame.Body.Instructions[0];
pauseGameIl.InsertBefore(firstPauseInstruction, pauseGameIl.Create(OpCodes.Ldarg_1));
pauseGameIl.InsertBefore(firstPauseInstruction, pauseGameIl.Create(OpCodes.Call, setVirtualControlsPaused));

// The actual mobile Pause Button is a Rewired.ComponentControls.TouchButton.
// Bind its ButtonDownEvent directly to the original MenuManager.PauseGame(true)
// so the visible control does not depend on the Rewired "Pause" action map.
var startMethod = menuManager.Methods.FirstOrDefault(m => m.Name == "Start" && m.HasBody);
if (startMethod is null || startMethod.Body.Instructions.Count == 0)
{
    Console.Error.WriteLine("MenuManager.Start was not found; refusing to ship without the mobile Pause Button binding.");
    return 13;
}

var pauseButtonCompatibilityType = new TypeReference(
    "Amanda.AndroidCompatibility",
    "PauseButtonCompatibility",
    module,
    compatibilityName);
var bindPauseButton = new MethodReference(
    "Bind",
    module.TypeSystem.Void,
    pauseButtonCompatibilityType)
{
    HasThis = false,
    CallingConvention = MethodCallingConvention.Default
};
bindPauseButton.Parameters.Add(new ParameterDefinition(componentType));

var startIl = startMethod.Body.GetILProcessor();
var firstStartInstruction = startMethod.Body.Instructions[0];
startIl.InsertBefore(firstStartInstruction, startIl.Create(OpCodes.Ldarg_0));
startIl.InsertBefore(firstStartInstruction, startIl.Create(OpCodes.Call, bindPauseButton));

Console.WriteLine("Bound the actual Rewired Pause Button.ButtonDownEvent directly to MenuManager.PauseGame(true).");
Console.WriteLine("Preserved MenuManager.Update's original keyboard Pause action.");
Console.WriteLine("Patched PauseGame to disable virtual gameplay controls only while the pause menu is open and restore them on resume.");
Console.WriteLine("Patched ConfirmationWindow.OpenConfirmationWindow: No calls the original close method; Yes remains Application.Quit.");

module.Write(temporaryPath);
File.Copy(temporaryPath, assemblyPath, overwrite: true);
File.Delete(temporaryPath);

Console.WriteLine("Patched ShowFPS: the visual FPS overlay is disabled; FPSBypass is preserved.");
Console.WriteLine("Patched TypingInput.Update: TMP focus is restored only when lost, not every frame.");
Console.WriteLine("Added Android physical-keyboard detection and focus-stability compatibility.");
Console.WriteLine("Patched MenuManager.PauseGame to pause touch controls and restore them on Resume.");
return 0;
