# Amanda Unity FPS patcher

This patcher modifies only `ShowFPS` in the shipped Unity Mono assembly, `Assembly-CSharp.dll`.

It disables the TextMeshPro value and the GameObject carrying the `ShowFPS` component at runtime. The separate `FPSBypass` component is deliberately preserved, so the game's existing 144 FPS frame-pacing setting is not removed.

The patcher fails closed if the expected class, methods, field, or Unity assembly reference is missing. It does not attempt a blind string replacement.

Run:

```bash
dotnet run --project tools/fps-patcher/Program.csproj -- Assembly-CSharp.dll
```

The APK build workflow downloads the currently published APK, applies this patch, realigns and signs the resulting package, verifies the APK signatures, and publishes a separate release so the original APK remains available.

Important: the repository currently contains a packaged Unity build rather than the complete editable Unity source project. This is a controlled patch to the shipped APK; it is not an engine upgrade or a full Unity Editor rebuild.
