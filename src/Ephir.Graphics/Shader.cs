using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace Ephir.Graphics;

/// <summary>A compiled WGSL shader module. Holds any number of vertex/fragment entry points.</summary>
public sealed unsafe class Shader : IDisposable
{
    readonly GraphicsDevice _device;
    internal ShaderModule* Handle { get; private set; }
    public string Name { get; }

    Shader(GraphicsDevice device, ShaderModule* handle, string name)
    {
        _device = device;
        Handle = handle;
        Name = name;
    }

    /// <summary>Compiles WGSL source. Returns null (and logs the error) if it does not compile.</summary>
    public static Shader? FromWgsl(GraphicsDevice device, string source, string name = "shader")
    {
        var api = device.Api;
        var code = SilkMarshal.StringToPtr(source, NativeStringEncoding.UTF8); // comments can be in any language
        var label = SilkMarshal.StringToPtr(name, NativeStringEncoding.UTF8);
        try
        {
            var wgsl = new ShaderModuleWGSLDescriptor
            {
                Chain = new ChainedStruct { SType = SType.ShaderModuleWgslDescriptor },
                Code = (byte*)code,
            };
            var desc = new ShaderModuleDescriptor
            {
                NextInChain = (ChainedStruct*)&wgsl,
                Label = (byte*)label,
            };
            int errorsBefore = device.ErrorCount;
            var module = api.DeviceCreateShaderModule(device.Device, &desc);
            if (module is null || device.ErrorCount != errorsBefore)
            {
                if (module is not null) api.ShaderModuleRelease(module);
                Log.Error($"Shader '{name}' failed to compile.");
                return null;
            }
            return new Shader(device, module, name);
        }
        finally
        {
            SilkMarshal.Free(code);
            SilkMarshal.Free(label);
        }
    }

    /// <summary>Loads and compiles a .wgsl file from the game's Assets folder.</summary>
    public static Shader? Load(GraphicsDevice device, string assetPath) =>
        FromWgsl(device, Assets.ReadText(assetPath), assetPath);

    public void Dispose()
    {
        if (Handle is null) return;
        _device.Api.ShaderModuleRelease(Handle);
        Handle = null;
    }
}
