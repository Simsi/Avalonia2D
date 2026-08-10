using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Sprites;

/// <summary>
/// Stack-only high-throughput mutation façade for SpriteStore2D. Mutations are applied directly
/// to the dense store, while change-journal records are coalesced by sprite slot and committed once
/// when the writer is disposed. Use this for simulation hot loops; Sprite2D remains the ergonomic
/// object façade for ordinary authoring code.
/// </summary>
public ref struct SpriteMutationWriter2D
{
    private SpriteStore2D? _store;
    private readonly int _token;

    internal SpriteMutationWriter2D(SpriteStore2D store, int token)
    {
        _store = store;
        _token = token;
    }

    public bool IsActive => _store is not null;

    public void SetDescriptor(SpriteHandle2D handle, SpriteDescriptor2D descriptor)
        => Store.MutationSetDescriptor(_token, handle, descriptor);

    public void SetTransform(SpriteHandle2D handle, Vector2 position, Vector2 size, float rotation, Vector2 pivot)
        => Store.MutationSetTransform(_token, handle, position, size, rotation, pivot);

    public void SetTransform(SpriteHandle2D handle, Vector2 position, Vector2 size, float rotation)
        => Store.MutationSetTransform(_token, handle, position, size, rotation, new Vector2(0.5f));

    public void SetTransform(SpriteHandle2D handle, Vector2 position, Vector2 size)
        => Store.MutationSetTransform(_token, handle, position, size, 0f, new Vector2(0.5f));

    public void SetPosition(SpriteHandle2D handle, Vector2 position)
        => Store.MutationSetPosition(_token, handle, position);

    public void SetSize(SpriteHandle2D handle, Vector2 size)
        => Store.MutationSetSize(_token, handle, size);

    public void SetRotation(SpriteHandle2D handle, float rotation)
        => Store.MutationSetRotation(_token, handle, rotation);

    public void SetPivot(SpriteHandle2D handle, Vector2 pivot)
        => Store.MutationSetPivot(_token, handle, pivot);

    public void SetUvRect(SpriteHandle2D handle, SpriteUvRect2D uvRect)
        => Store.MutationSetUvRect(_token, handle, uvRect);

    public void SetTint(SpriteHandle2D handle, ColorRgba2D tint)
        => Store.MutationSetTint(_token, handle, tint);

    public void SetOpacity(SpriteHandle2D handle, float opacity)
        => Store.MutationSetOpacity(_token, handle, opacity);

    public void SetLayerOrder(SpriteHandle2D handle, int layer, int orderInLayer)
        => Store.MutationSetLayerOrder(_token, handle, layer, orderInLayer);

    public void SetTexture(SpriteHandle2D handle, SpriteTextureHandle2D texture, SpriteSampling2D sampling = SpriteSampling2D.Linear)
        => Store.MutationSetTexture(_token, handle, texture, 0, sampling);

    public void SetTexture(SpriteHandle2D handle, SpriteTextureHandle2D texture, int textureLayer, SpriteSampling2D sampling = SpriteSampling2D.Linear)
        => Store.MutationSetTexture(_token, handle, texture, textureLayer, sampling);

    public void SetFlags(SpriteHandle2D handle, SpriteFlags2D flags)
        => Store.MutationSetFlags(_token, handle, flags);

    public void SetNode(SpriteHandle2D handle, NodeHandle2D node)
        => Store.MutationSetNode(_token, handle, node);

    public void SetMaterial(
        SpriteHandle2D handle,
        SpriteBlendMode2D blendMode,
        SpriteShaderVariant2D shaderVariant = SpriteShaderVariant2D.Textured,
        float alphaCutoff = 0.5f)
        => Store.MutationSetMaterial(_token, handle, blendMode, shaderVariant, alphaCutoff);

    public void SetBatchPolicy(SpriteHandle2D handle, int batchGroup, SpriteBatchMode2D batchMode)
        => Store.MutationSetBatchPolicy(_token, handle, batchGroup, batchMode);

    public void SetTransforms(ReadOnlySpan<SpriteTransformUpdate2D> updates)
    {
        for (var index = 0; index < updates.Length; index++)
        {
            ref readonly var update = ref updates[index];
            SetTransform(update.Handle, update.Position, update.Size, update.Rotation, update.Pivot);
        }
    }

    public void Dispose()
    {
        var store = _store;
        _store = null;
        store?.CommitMutationBatch(_token);
    }

    private SpriteStore2D Store => _store ?? throw new ObjectDisposedException(nameof(SpriteMutationWriter2D));
}
