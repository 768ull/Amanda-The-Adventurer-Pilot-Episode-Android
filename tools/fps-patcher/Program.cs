using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 2 || !File.Exists(args[0]) || !File.Exists(args[1]))
{
    Console.Error.WriteLine("Usage: FpsPatcher <Assembly-CSharp.dll> <Amanda.KeyboardCompatibility.dll>");
    return 2;
}

var assemblyPath = Path.GetFullPath(args[0]);
var temporaryPath = assemblyPath + ".patched";

using var module = ModuleDefinition.ReadModule(
    assemblyPath,
    new ReaderParameters { InMemory = true, ReadWrite = false });

// Capture the original gameplay/pause methods before patching. These must remain
// byte-for-byte equivalent at the IL instruction level in the modified assembly.
var menuManager = module.Types.FirstOrDefault(t => t.FullName == "MenuManager");
if (menuManager is null)
{
    Console.Error.WriteLine("MenuManager was not found; refusing to patch an unknown game layout.");
    return 12;
}

var protectedMethods = new Dictionary<string, string>();
foreach (var methodName in new[] { "Update", "PauseGame", "Start" })
{
    var method = menuManager.Methods.FirstOrDefault(m => m.Name == methodName && m.HasBody);
    if (method is null)
    {
        Console.Error.WriteLine($"MenuManager.{methodName} was not found; refusing to patch an unknown game layout.");
        return 13;
    }

    protectedMethods.Add(methodName, Fingerprint(method));
}

var showFps = module.Types.FirstOrDefault(t => t.FullName == "ShowFPS");
if (showFps is null)
{
    Console.Error.WriteLine("Could not find ShowFPS in Assembly-CSharp.dll; refusing to produce an unchanged APK.");
    return 3;
}

var showFpsAwake = showFps.Methods.FirstOrDefault(m => m.Name == "Awake" && m.HasBody);
if (showFpsAwake is null)
{
    Console.Error.WriteLine("ShowFPS.Awake is missing; refusing to patch an unknown overlay.");
    return 4;
}

var coreModule = module.AssemblyReferences.FirstOrDefault(a => a.Name == "UnityEngine.CoreModule")
    ?? throw new InvalidOperationException("UnityEngine.CoreModule reference was not found.");

var behaviourType = new TypeReference("UnityEngine", "Behaviour", module, coreModule);
var setEnabled = new MethodReference("set_enabled", module.TypeSystem.Void, behaviourType)
{
    HasThis = true,
    CallingConvention = MethodCallingConvention.Default
};
setEnabled.Parameters.Add(new ParameterDefinition(module.TypeSystem.Boolean));

var componentType = new TypeReference("UnityEngine", "Component", module, coreModule);
var textField = showFps.Fields.FirstOrDefault(f => f.Name == "Text");
if (textField is null)
{
    Console.Error.WriteLine("ShowFPS.Text was not found; refusing to patch an unknown overlay.");
    return 5;
}

// IMPORTANT: disable only the FPS Text component and ShowFPS script.
// Never deactivate their GameObjects: those objects may also host the HUD,
// pause button, or other scene controls. FPSBypass and all sibling components
// remain enabled.
showFpsAwake.Body = new MethodBody(showFpsAwake) { InitLocals = false };
var fpsIl = showFpsAwake.Body.GetILProcessor();
fpsIl.Append(fpsIl.Create(OpCodes.Ldarg_0));
fpsIl.Append(fpsIl.Create(OpCodes.Ldfld, textField));
fpsIl.Append(fpsIl.Create(OpCodes.Ldc_I4_0));
fpsIl.Append(fpsIl.Create(OpCodes.Callvirt, setEnabled));
fpsIl.Append(fpsIl.Create(OpCodes.Ldarg_0));
fpsIl.Append(fpsIl.Create(OpCodes.Ldc_I4_0));
fpsIl.Append(fpsIl.Create(OpCodes.Callvirt, setEnabled));
fpsIl.Append(fpsIl.Create(OpCodes.Ret));

// Unity 6's Android TMP input can lose focus with a physical keyboard attached.
// Delegate TypingInput.Update to the compatibility helper instead of selecting,
// reactivating, and repositioning the caret on every rendered frame.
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

// Restore the Quit button's complete expected action explicitly:
 // route it to the original ConfirmationWindow.OpenConfirmationWindow method,
 // passing the exact original prompt and Application.Quit callback. The helper
 // also connects No to the original CloseConfirmationWindowButton method.
var confirmationWindowType = module.Types.FirstOrDefault(t => t.FullName == "ConfirmationWindow");
if (confirmationWindowType is null ||
    !confirmationWindowType.Methods.Any(m => m.Name == "OpenConfirmationWindow" && m.HasBody) ||
    !confirmationWindowType.Methods.Any(m => m.Name == "CloseConfirmationWindowButton" && m.HasBody))
{
    Console.Error.WriteLine("ConfirmationWindow open/close methods were not found; refusing to patch an unknown quit dialog.");
    return 10;
}

var mainPauseScreen = module.Types.FirstOrDefault(t => t.FullName == "MainPauseScreen");
var quitButton = mainPauseScreen?.Methods.FirstOrDefault(
    m => m.Name == "QuitButton" && m.HasBody && m.Parameters.Count == 0);
if (mainPauseScreen is null || quitButton is null || quitButton.ReturnType.MetadataType != MetadataType.Void)
{
    Console.Error.WriteLine("MainPauseScreen.QuitButton() was not found; refusing to patch an unknown exit control.");
    return 11;
}

var showQuitConfirmation = new MethodReference(
    "ShowQuitConfirmation",
    module.TypeSystem.Void,
    new TypeReference("Amanda.AndroidCompatibility", "QuitConfirmationCompatibility", module, compatibilityName))
{
    HasThis = false,
    CallingConvention = MethodCallingConvention.Default
};

// Only this UI action is redirected. The helper invokes the original game's
// confirmation window with the original message and original Application.Quit
// callback. MenuManager and all Rewired/gameplay methods remain unchanged.
quitButton.Body = new MethodBody(quitButton) { InitLocals = false };
var quitIl = quitButton.Body.GetILProcessor();
quitIl.Append(quitIl.Create(OpCodes.Call, showQuitConfirmation));
quitIl.Append(quitIl.Create(OpCodes.Ret));

// Explicit guard: no part of the pause/gameplay input pipeline may be modified.
foreach (var pair in protectedMethods)
{
    var method = menuManager.Methods.First(m => m.Name == pair.Key && m.HasBody);
    if (Fingerprint(method) != pair.Value)
    {
        Console.Error.WriteLine($"Refusing to write: MenuManager.{pair.Key} changed unexpectedly.");
        return 14;
    }

    Console.WriteLine($"Verified unchanged original gameplay method: MenuManager.{pair.Key}.");
}

Console.WriteLine("PauseButton, MenuManager, Rewired touch controls, and gameplay input mappings are not patched.");
Console.WriteLine("Patched MainPauseScreen.QuitButton to show the original confirmation window; No calls the original close method and Yes keeps Application.Quit.");

module.Write(temporaryPath);
File.Copy(temporaryPath, assemblyPath, overwrite: true);
File.Delete(temporaryPath);

Console.WriteLine("Patched ShowFPS: disabled only the FPS text and ShowFPS component; shared GameObjects and FPSBypass remain active.");
Console.WriteLine("Patched TypingInput.Update: TMP focus is restored only when lost, not every frame.");
Console.WriteLine("Added Android physical-keyboard detection and focus-stability compatibility.");
return 0;

static string Fingerprint(MethodDefinition method)
{
    if (!method.HasBody)
        return "no-body";

    var instructions = string.Join(
        "\n",
        method.Body.Instructions.Select(instruction =>
            $"{instruction.Offset:X4}:{instruction.OpCode.Code}:{instruction.Operand}"));

    var handlers = string.Join(
        "\n",
        method.Body.ExceptionHandlers.Select(handler =>
            $"{handler.HandlerType}:{handler.TryStart?.Offset}:{handler.TryEnd?.Offset}:{handler.HandlerStart?.Offset}:{handler.HandlerEnd?.Offset}:{handler.CatchType?.FullName}"));

    return instructions + "\nEH\n" + handlers;
}
