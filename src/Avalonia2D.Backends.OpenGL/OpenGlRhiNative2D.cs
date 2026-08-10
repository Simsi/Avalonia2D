using System.Runtime.InteropServices;
using Avalonia.OpenGL;

namespace Avalonia2D.Backends.OpenGL;

internal sealed class OpenGlRhiNative2D
{
    public OpenGlRhiNative2D(GlInterface gl)
    {
        ArgumentNullException.ThrowIfNull(gl);
        Disable = Required<GlDisableDelegate>(gl, "glDisable");
        Enable = Required<GlEnableDelegate>(gl, "glEnable");
        BlendFuncSeparate = Required<GlBlendFuncSeparateDelegate>(gl, "glBlendFuncSeparate");
        BlendEquationSeparate = Required<GlBlendEquationSeparateDelegate>(gl, "glBlendEquationSeparate");
        BlendColor = Required<GlBlendColorDelegate>(gl, "glBlendColor");
        ColorMask = Required<GlColorMaskDelegate>(gl, "glColorMask");
        DepthMask = Required<GlDepthMaskDelegate>(gl, "glDepthMask");
        DepthFunc = Required<GlDepthFuncDelegate>(gl, "glDepthFunc");
        _depthRangef = Optional<GlDepthRangefDelegate>(gl, "glDepthRangef");
        _depthRange = Optional<GlDepthRangeDelegate>(gl, "glDepthRange");
        if (_depthRangef is null && _depthRange is null) throw new NotSupportedException("Required OpenGL depth-range entry point is unavailable.");
        StencilFuncSeparate = Required<GlStencilFuncSeparateDelegate>(gl, "glStencilFuncSeparate");
        StencilOpSeparate = Required<GlStencilOpSeparateDelegate>(gl, "glStencilOpSeparate");
        StencilMaskSeparate = Required<GlStencilMaskSeparateDelegate>(gl, "glStencilMaskSeparate");
        CullFace = Required<GlCullFaceDelegate>(gl, "glCullFace");
        FrontFace = Required<GlFrontFaceDelegate>(gl, "glFrontFace");
        Scissor = Required<GlScissorDelegate>(gl, "glScissor");
        _clearDepthf = Optional<GlClearDepthfDelegate>(gl, "glClearDepthf");
        _clearDepth = Optional<GlClearDepthDelegate>(gl, "glClearDepth");
        if (_clearDepthf is null && _clearDepth is null) throw new NotSupportedException("Required OpenGL clear-depth entry point is unavailable.");
        ClearStencil = Required<GlClearStencilDelegate>(gl, "glClearStencil");
        BufferSubData = Required<GlBufferSubDataDelegate>(gl, "glBufferSubData");
        CopyBufferSubData = Required<GlCopyBufferSubDataDelegate>(gl, "glCopyBufferSubData");
        TexSubImage2D = Required<GlTexSubImage2DDelegate>(gl, "glTexSubImage2D");
        TexImage3D = Required<GlTexImage3DDelegate>(gl, "glTexImage3D");
        TexSubImage3D = Required<GlTexSubImage3DDelegate>(gl, "glTexSubImage3D");
        GenerateMipmap = Required<GlGenerateMipmapDelegate>(gl, "glGenerateMipmap");
        GenSamplers = Required<GlGenSamplersDelegate>(gl, "glGenSamplers");
        DeleteSamplers = Required<GlDeleteSamplersDelegate>(gl, "glDeleteSamplers");
        SamplerParameteri = Required<GlSamplerParameteriDelegate>(gl, "glSamplerParameteri");
        SamplerParameterf = Required<GlSamplerParameterfDelegate>(gl, "glSamplerParameterf");
        BindSampler = Required<GlBindSamplerDelegate>(gl, "glBindSampler");
        GenFramebuffers = Required<GlGenFramebuffersDelegate>(gl, "glGenFramebuffers");
        DeleteFramebuffers = Required<GlDeleteFramebuffersDelegate>(gl, "glDeleteFramebuffers");
        FramebufferTexture2D = Required<GlFramebufferTexture2DDelegate>(gl, "glFramebufferTexture2D");
        FramebufferTextureLayer = Required<GlFramebufferTextureLayerDelegate>(gl, "glFramebufferTextureLayer");
        CheckFramebufferStatus = Required<GlCheckFramebufferStatusDelegate>(gl, "glCheckFramebufferStatus");
        GenRenderbuffers = Required<GlGenRenderbuffersDelegate>(gl, "glGenRenderbuffers");
        BindRenderbuffer = Required<GlBindRenderbufferDelegate>(gl, "glBindRenderbuffer");
        RenderbufferStorageMultisample = Required<GlRenderbufferStorageMultisampleDelegate>(gl, "glRenderbufferStorageMultisample");
        DeleteRenderbuffers = Required<GlDeleteRenderbuffersDelegate>(gl, "glDeleteRenderbuffers");
        FramebufferRenderbuffer = Required<GlFramebufferRenderbufferDelegate>(gl, "glFramebufferRenderbuffer");
        BlitFramebuffer = Required<GlBlitFramebufferDelegate>(gl, "glBlitFramebuffer");
        _invalidateFramebuffer = Optional<GlInvalidateFramebufferDelegate>(gl, "glInvalidateFramebuffer", "glDiscardFramebufferEXT");
        GenVertexArrays = Required<GlGenVertexArraysDelegate>(gl, "glGenVertexArrays", "glGenVertexArraysOES");
        BindVertexArray = Required<GlBindVertexArrayDelegate>(gl, "glBindVertexArray", "glBindVertexArrayOES");
        DeleteVertexArrays = Required<GlDeleteVertexArraysDelegate>(gl, "glDeleteVertexArrays", "glDeleteVertexArraysOES");
        VertexAttribDivisor = Required<GlVertexAttribDivisorDelegate>(gl, "glVertexAttribDivisor", "glVertexAttribDivisorANGLE");
        VertexAttribIPointer = Required<GlVertexAttribIPointerDelegate>(gl, "glVertexAttribIPointer");
        DrawArraysInstanced = Required<GlDrawArraysInstancedDelegate>(gl, "glDrawArraysInstanced", "glDrawArraysInstancedANGLE");
        DrawElementsInstanced = Required<GlDrawElementsInstancedDelegate>(gl, "glDrawElementsInstanced", "glDrawElementsInstancedANGLE");
        BindBufferRange = Required<GlBindBufferRangeDelegate>(gl, "glBindBufferRange");
        BindBufferBase = Required<GlBindBufferBaseDelegate>(gl, "glBindBufferBase");
        BeginTransformFeedback = Required<GlBeginTransformFeedbackDelegate>(gl, "glBeginTransformFeedback");
        EndTransformFeedback = Required<GlEndTransformFeedbackDelegate>(gl, "glEndTransformFeedback");
        _transformFeedbackVaryings = Required<GlTransformFeedbackVaryingsDelegate>(gl, "glTransformFeedbackVaryings");
        GetUniformBlockIndex = Required<GlGetUniformBlockIndexDelegate>(gl, "glGetUniformBlockIndex");
        UniformBlockBinding = Required<GlUniformBlockBindingDelegate>(gl, "glUniformBlockBinding");
        Uniform1i = Required<GlUniform1iDelegate>(gl, "glUniform1i");
        PixelStorei = Required<GlPixelStoreiDelegate>(gl, "glPixelStorei");
        FenceSync = Required<GlFenceSyncDelegate>(gl, "glFenceSync");
        ClientWaitSync = Required<GlClientWaitSyncDelegate>(gl, "glClientWaitSync");
        DeleteSync = Required<GlDeleteSyncDelegate>(gl, "glDeleteSync");
        Flush = Required<GlFlushDelegate>(gl, "glFlush");
        GetString = Required<GlGetStringDelegate>(gl, "glGetString");
        GetIntegerv = Required<GlGetIntegervDelegate>(gl, "glGetIntegerv");
        _genQueries = Optional<GlGenQueriesDelegate>(gl, "glGenQueries", "glGenQueriesEXT");
        _deleteQueries = Optional<GlDeleteQueriesDelegate>(gl, "glDeleteQueries", "glDeleteQueriesEXT");
        _beginQuery = Optional<GlBeginQueryDelegate>(gl, "glBeginQuery", "glBeginQueryEXT");
        _endQuery = Optional<GlEndQueryDelegate>(gl, "glEndQuery", "glEndQueryEXT");
        _getQueryObjectiv = Optional<GlGetQueryObjectivDelegate>(gl, "glGetQueryObjectiv", "glGetQueryObjectivEXT");
        _getQueryObjectui64v = Optional<GlGetQueryObjectui64vDelegate>(gl, "glGetQueryObjectui64v", "glGetQueryObjectui64vEXT");
    }

    public GlDisableDelegate Disable { get; }
    public GlEnableDelegate Enable { get; }
    public GlBlendFuncSeparateDelegate BlendFuncSeparate { get; }
    public GlBlendEquationSeparateDelegate BlendEquationSeparate { get; }
    public GlBlendColorDelegate BlendColor { get; }
    public GlColorMaskDelegate ColorMask { get; }
    public GlDepthMaskDelegate DepthMask { get; }
    public GlDepthFuncDelegate DepthFunc { get; }
    public GlStencilFuncSeparateDelegate StencilFuncSeparate { get; }
    public GlStencilOpSeparateDelegate StencilOpSeparate { get; }
    public GlStencilMaskSeparateDelegate StencilMaskSeparate { get; }
    public GlCullFaceDelegate CullFace { get; }
    public GlFrontFaceDelegate FrontFace { get; }
    public GlScissorDelegate Scissor { get; }
    public GlClearStencilDelegate ClearStencil { get; }
    public GlBufferSubDataDelegate BufferSubData { get; }
    public GlCopyBufferSubDataDelegate CopyBufferSubData { get; }
    public GlTexSubImage2DDelegate TexSubImage2D { get; }
    public GlTexImage3DDelegate TexImage3D { get; }
    public GlTexSubImage3DDelegate TexSubImage3D { get; }
    public GlGenerateMipmapDelegate GenerateMipmap { get; }
    public GlGenSamplersDelegate GenSamplers { get; }
    public GlDeleteSamplersDelegate DeleteSamplers { get; }
    public GlSamplerParameteriDelegate SamplerParameteri { get; }
    public GlSamplerParameterfDelegate SamplerParameterf { get; }
    public GlBindSamplerDelegate BindSampler { get; }
    public GlGenFramebuffersDelegate GenFramebuffers { get; }
    public GlDeleteFramebuffersDelegate DeleteFramebuffers { get; }
    public GlFramebufferTexture2DDelegate FramebufferTexture2D { get; }
    public GlFramebufferTextureLayerDelegate FramebufferTextureLayer { get; }
    public GlCheckFramebufferStatusDelegate CheckFramebufferStatus { get; }
    public GlGenRenderbuffersDelegate GenRenderbuffers { get; }
    public GlBindRenderbufferDelegate BindRenderbuffer { get; }
    public GlRenderbufferStorageMultisampleDelegate RenderbufferStorageMultisample { get; }
    public GlDeleteRenderbuffersDelegate DeleteRenderbuffers { get; }
    public GlFramebufferRenderbufferDelegate FramebufferRenderbuffer { get; }
    public GlBlitFramebufferDelegate BlitFramebuffer { get; }
    public GlGenVertexArraysDelegate GenVertexArrays { get; }
    public GlBindVertexArrayDelegate BindVertexArray { get; }
    public GlDeleteVertexArraysDelegate DeleteVertexArrays { get; }
    public GlVertexAttribDivisorDelegate VertexAttribDivisor { get; }
    public GlVertexAttribIPointerDelegate VertexAttribIPointer { get; }
    public GlDrawArraysInstancedDelegate DrawArraysInstanced { get; }
    public GlDrawElementsInstancedDelegate DrawElementsInstanced { get; }
    public GlBindBufferRangeDelegate BindBufferRange { get; }
    public GlBindBufferBaseDelegate BindBufferBase { get; }
    public GlBeginTransformFeedbackDelegate BeginTransformFeedback { get; }
    public GlEndTransformFeedbackDelegate EndTransformFeedback { get; }
    public GlGetUniformBlockIndexDelegate GetUniformBlockIndex { get; }
    public GlUniformBlockBindingDelegate UniformBlockBinding { get; }
    public GlUniform1iDelegate Uniform1i { get; }
    public GlPixelStoreiDelegate PixelStorei { get; }
    public GlFenceSyncDelegate FenceSync { get; }
    public GlClientWaitSyncDelegate ClientWaitSync { get; }
    public GlDeleteSyncDelegate DeleteSync { get; }
    public GlFlushDelegate Flush { get; }
    public GlGetStringDelegate GetString { get; }
    public GlGetIntegervDelegate GetIntegerv { get; }


    private readonly GlClearDepthfDelegate? _clearDepthf;
    private readonly GlClearDepthDelegate? _clearDepth;
    private readonly GlDepthRangefDelegate? _depthRangef;
    private readonly GlDepthRangeDelegate? _depthRange;
    private readonly GlInvalidateFramebufferDelegate? _invalidateFramebuffer;
    private readonly GlTransformFeedbackVaryingsDelegate _transformFeedbackVaryings;
    private readonly GlGenQueriesDelegate? _genQueries;
    private readonly GlDeleteQueriesDelegate? _deleteQueries;
    private readonly GlBeginQueryDelegate? _beginQuery;
    private readonly GlEndQueryDelegate? _endQuery;
    private readonly GlGetQueryObjectivDelegate? _getQueryObjectiv;
    private readonly GlGetQueryObjectui64vDelegate? _getQueryObjectui64v;

    public bool SupportsTimerQueries => _genQueries is not null && _deleteQueries is not null && _beginQuery is not null &&
        _endQuery is not null && _getQueryObjectiv is not null && _getQueryObjectui64v is not null;
    public bool SupportsFramebufferInvalidation => _invalidateFramebuffer is not null;

    public int BeginTimeElapsedQuery(int target)
    {
        if (!SupportsTimerQueries) return 0;
        var ids = new int[1];
        _genQueries!(1, ids);
        if (ids[0] == 0) return 0;
        _beginQuery!(target, ids[0]);
        return ids[0];
    }

    public void EndTimeElapsedQuery(int target)
    {
        if (SupportsTimerQueries) _endQuery!(target);
    }

    public bool TryGetQueryResult(int query, int availabilityParameter, int resultParameter, out ulong nanoseconds)
    {
        nanoseconds = 0;
        if (!SupportsTimerQueries || query == 0) return false;
        _getQueryObjectiv!(query, availabilityParameter, out var available);
        if (available == 0) return false;
        _getQueryObjectui64v!(query, resultParameter, out nanoseconds);
        return true;
    }

    public void DeleteQuery(int query)
    {
        if (!SupportsTimerQueries || query == 0) return;
        _deleteQueries!(1, [query]);
    }

    public void SetClearDepth(float depth)
    {
        if (_clearDepthf is not null) _clearDepthf(depth);
        else _clearDepth!(depth);
    }

    public void SetDepthRange(float minimum, float maximum)
    {
        if (_depthRangef is not null) _depthRangef(minimum, maximum);
        else _depthRange!(minimum, maximum);
    }

    public void InvalidateFramebuffer(int target, int[] attachments)
    {
        if (_invalidateFramebuffer is null || attachments.Length == 0) return;
        _invalidateFramebuffer(target, attachments.Length, attachments);
    }

    public void ConfigureTransformFeedbackVaryings(int program, IReadOnlyList<string> varyings, int bufferMode)
    {
        ArgumentNullException.ThrowIfNull(varyings);
        if (varyings.Count == 0) return;
        var strings = new IntPtr[varyings.Count];
        var pointerArray = IntPtr.Zero;
        try
        {
            for (var index = 0; index < varyings.Count; index++)
            {
                if (string.IsNullOrWhiteSpace(varyings[index])) throw new ArgumentException("Transform-feedback varying names cannot be empty.", nameof(varyings));
                strings[index] = Marshal.StringToHGlobalAnsi(varyings[index]);
            }
            pointerArray = Marshal.AllocHGlobal(IntPtr.Size * strings.Length);
            Marshal.Copy(strings, 0, pointerArray, strings.Length);
            _transformFeedbackVaryings(program, strings.Length, pointerArray, bufferMode);
        }
        finally
        {
            if (pointerArray != IntPtr.Zero) Marshal.FreeHGlobal(pointerArray);
            foreach (var pointer in strings) if (pointer != IntPtr.Zero) Marshal.FreeHGlobal(pointer);
        }
    }

    public string GetStringValue(int name)
    {
        var pointer = GetString(name);
        return pointer == IntPtr.Zero ? string.Empty : Marshal.PtrToStringAnsi(pointer) ?? string.Empty;
    }

    public int GetInteger(int name)
    {
        GetIntegerv(name, out var value);
        return value;
    }

    private static T? Optional<T>(GlInterface gl, params string[] names) where T : Delegate
    {
        foreach (var name in names)
        {
            var pointer = gl.GetProcAddress(name);
            if (pointer != IntPtr.Zero) return Marshal.GetDelegateForFunctionPointer<T>(pointer);
        }
        return null;
    }

    private static T Required<T>(GlInterface gl, params string[] names) where T : Delegate
    {
        foreach (var name in names)
        {
            var pointer = gl.GetProcAddress(name);
            if (pointer != IntPtr.Zero) return Marshal.GetDelegateForFunctionPointer<T>(pointer);
        }
        throw new NotSupportedException($"Required OpenGL entry point is unavailable: {string.Join(" or ", names)}. No fallback path is permitted.");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDisableDelegate(int capability);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlEnableDelegate(int capability);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBlendFuncSeparateDelegate(int sourceRgb, int destinationRgb, int sourceAlpha, int destinationAlpha);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBlendEquationSeparateDelegate(int rgb, int alpha);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBlendColorDelegate(float red, float green, float blue, float alpha);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlColorMaskDelegate(byte red, byte green, byte blue, byte alpha);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDepthMaskDelegate(byte enabled);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDepthFuncDelegate(int function);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDepthRangefDelegate(float minimum, float maximum);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDepthRangeDelegate(double minimum, double maximum);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlStencilFuncSeparateDelegate(int face, int function, int reference, uint mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlStencilOpSeparateDelegate(int face, int stencilFail, int depthFail, int pass);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlStencilMaskSeparateDelegate(int face, uint mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlCullFaceDelegate(int mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlFrontFaceDelegate(int mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlScissorDelegate(int x, int y, int width, int height);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlClearDepthfDelegate(float depth);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlClearDepthDelegate(double depth);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlClearStencilDelegate(int stencil);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBufferSubDataDelegate(int target, IntPtr offset, IntPtr size, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlCopyBufferSubDataDelegate(int readTarget, int writeTarget, IntPtr readOffset, IntPtr writeOffset, IntPtr size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlTexSubImage2DDelegate(int target, int level, int x, int y, int width, int height, int format, int type, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlTexImage3DDelegate(int target, int level, int internalFormat, int width, int height, int depth, int border, int format, int type, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlTexSubImage3DDelegate(int target, int level, int x, int y, int z, int width, int height, int depth, int format, int type, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlGenerateMipmapDelegate(int target);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlGenSamplersDelegate(int count, [Out] int[] samplers);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDeleteSamplersDelegate(int count, int[] samplers);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlSamplerParameteriDelegate(int sampler, int parameter, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlSamplerParameterfDelegate(int sampler, int parameter, float value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBindSamplerDelegate(int unit, int sampler);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlGenFramebuffersDelegate(int count, [Out] int[] framebuffers);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDeleteFramebuffersDelegate(int count, int[] framebuffers);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlFramebufferTexture2DDelegate(int target, int attachment, int textureTarget, int texture, int level);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlFramebufferTextureLayerDelegate(int target, int attachment, int texture, int level, int layer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int GlCheckFramebufferStatusDelegate(int target);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlGenRenderbuffersDelegate(int count, [Out] int[] renderbuffers);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBindRenderbufferDelegate(int target, int renderbuffer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlRenderbufferStorageMultisampleDelegate(int target, int samples, int internalFormat, int width, int height);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDeleteRenderbuffersDelegate(int count, int[] renderbuffers);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlFramebufferRenderbufferDelegate(int target, int attachment, int renderbufferTarget, int renderbuffer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBlitFramebufferDelegate(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, uint mask, int filter);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlInvalidateFramebufferDelegate(int target, int count, int[] attachments);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlGenVertexArraysDelegate(int count, [Out] int[] arrays);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBindVertexArrayDelegate(int array);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDeleteVertexArraysDelegate(int count, int[] arrays);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlVertexAttribDivisorDelegate(int index, int divisor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlVertexAttribIPointerDelegate(int index, int size, int type, int stride, IntPtr pointer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDrawArraysInstancedDelegate(int mode, int first, int count, int instanceCount);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDrawElementsInstancedDelegate(int mode, int count, int type, IntPtr indices, int instanceCount);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBindBufferRangeDelegate(int target, int index, int buffer, IntPtr offset, IntPtr size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBindBufferBaseDelegate(int target, int index, int buffer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBeginTransformFeedbackDelegate(int primitiveMode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlEndTransformFeedbackDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlTransformFeedbackVaryingsDelegate(int program, int count, IntPtr varyings, int bufferMode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate uint GlGetUniformBlockIndexDelegate(int program, [MarshalAs(UnmanagedType.LPStr)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlUniformBlockBindingDelegate(int program, uint blockIndex, uint binding);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlUniform1iDelegate(int location, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlPixelStoreiDelegate(int name, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate IntPtr GlFenceSyncDelegate(int condition, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int GlClientWaitSyncDelegate(IntPtr sync, uint flags, ulong timeout);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDeleteSyncDelegate(IntPtr sync);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlFlushDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate IntPtr GlGetStringDelegate(int name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlGetIntegervDelegate(int name, out int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlGenQueriesDelegate(int count, [Out] int[] queries);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlDeleteQueriesDelegate(int count, int[] queries);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlBeginQueryDelegate(int target, int query);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlEndQueryDelegate(int target);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlGetQueryObjectivDelegate(int query, int parameter, out int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void GlGetQueryObjectui64vDelegate(int query, int parameter, out ulong value);
}
