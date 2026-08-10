# Avalonia2D.Editor

Desktop-only authoring/tooling package for Avalonia2D.

Stage 9.9 binds `EditorSession2D` directly to `Engine2D`, so hierarchy/selection, undo/redo, scene validation, prefab capture and save/load use the same high-level engine serialization path as applications. The inspector reports built-in engine components together with registered custom components, while `EngineEditorPanel2D` provides the embeddable Avalonia hierarchy/inspector/asset-alias surface. `EditorDebugDraw2D` continues to use the GPU vector renderer rather than a CPU bitmap overlay.

Asset aliases shown by the editor are persistence identities, not device-local GPU handles. Runtime texture/font/tileset objects required by high-level scene or prefab loading must be bound through `EngineAssetBindings2D` before load/instantiate preflight.
