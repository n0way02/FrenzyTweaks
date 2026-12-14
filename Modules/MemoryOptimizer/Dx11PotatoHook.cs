using System;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;

namespace FrenzyTweaks.Modules.MemoryOptimizer;

/// <summary>
/// Safe DirectX 11 ID3D11Device::CreateTexture2D (vtable slot 5) mip-skip hook ("Potato / PS1 Smooth Textures").
/// Strictly targets static, mipmapped 3D ShaderResource textures (map, terrain, gear, props) while leaving
/// ALL UI, fonts, icons, minimaps, ImGui, render targets, depth buffers, and cubemaps 100% untouched.
/// Falls back automatically to the original CreateTexture2D call if any modified descriptor is rejected.
/// </summary>
public sealed unsafe class Dx11PotatoHook : IDisposable
{
    private const uint D3D11BindShaderResource = 0x8;
    private const uint D3D11UsageDefault = 0;
    private const uint D3D11UsageImmutable = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiSampleDesc
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11Texture2DDesc
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public DxgiSampleDesc SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11SubresourceData
    {
        public nint pSysMem;
        public uint SysMemPitch;
        public uint SysMemSlicePitch;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateTexture2DDelegate(
        nint thisPtr,
        D3D11Texture2DDesc* pDesc,
        D3D11SubresourceData* pInitialData,
        nint* ppTexture2D);

    private readonly MemoryOptimizerConfig cfg;
    private Hook<CreateTexture2DDelegate>? hook;
    private bool initAttempted;

    private long downscaledCount;
    private long estimatedSavedBytes;

    public bool IsHooked => hook != null && hook.IsEnabled;
    public long DownscaledCount => Interlocked.Read(ref downscaledCount);
    public long EstimatedSavedBytes => Interlocked.Read(ref estimatedSavedBytes);

    public Dx11PotatoHook(MemoryOptimizerConfig config)
    {
        cfg = config;
        if (cfg.PotatoTexturesEnabled)
            EnsureEnabled();
    }

    public void SyncState()
    {
        if (cfg.PotatoTexturesEnabled)
            EnsureEnabled();
        else
            Disable();
    }

    private void EnsureEnabled()
    {
        if (hook != null)
        {
            if (!hook.IsEnabled) hook.Enable();
            return;
        }

        if (initAttempted) return;
        initAttempted = true;

        try
        {
            var gfxDevice = Device.Instance();
            if (gfxDevice == null) return;

            var d3d11Dev = (nint)gfxDevice->D3D11Forwarder;
            if (d3d11Dev == nint.Zero) return;

            var vtable = *(nint*)d3d11Dev;
            if (vtable == nint.Zero) return;

            // ID3D11Device::CreateTexture2D is vtable slot 5:
            // IUnknown(0..2), CreateBuffer(3), CreateTexture1D(4), CreateTexture2D(5)
            var createTex2DPtr = *((nint*)vtable + 5);
            if (createTex2DPtr == nint.Zero) return;

            hook = Plugin.GameInteropProvider.HookFromAddress<CreateTexture2DDelegate>(createTex2DPtr, DetourCreateTexture2D);
            hook.Enable();
            Plugin.Log.Info($"[MemoryOptimizer] DX11 Potato Textures hook enabled at 0x{createTex2DPtr:X}.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[MemoryOptimizer] Failed to initialize DX11 CreateTexture2D hook.");
        }
    }

    private void Disable()
    {
        if (hook != null && hook.IsEnabled)
        {
            hook.Disable();
            Plugin.Log.Info("[MemoryOptimizer] DX11 Potato Textures hook disabled.");
        }
    }

    private int DetourCreateTexture2D(
        nint thisPtr,
        D3D11Texture2DDesc* pDesc,
        D3D11SubresourceData* pInitialData,
        nint* ppTexture2D)
    {
        if (cfg.PotatoTexturesEnabled
            && pDesc != null
            && pInitialData != null
            && pDesc->ArraySize == 1
            && pDesc->SampleDesc.Count <= 1
            && pDesc->BindFlags == D3D11BindShaderResource
            && pDesc->MiscFlags == 0
            && (pDesc->Usage == D3D11UsageDefault || pDesc->Usage == D3D11UsageImmutable)
            && pDesc->MipLevels > 2
            && (pDesc->Width >= 256 || pDesc->Height >= 256)
            && (pDesc->Width & 3) == 0
            && (pDesc->Height & 3) == 0)
        {
            var targetSkip = Math.Clamp(cfg.PotatoTextureMipSkip, 1, 4);
            var actualSkip = 0;
            var w = pDesc->Width;
            var h = pDesc->Height;

            // Step down mip levels safely, keeping dimensions >= 32 and multiple of 4 (BCn block alignment)
            while (actualSkip < targetSkip
                && (pDesc->MipLevels - (uint)actualSkip) > 2
                && (w >> 1) >= 32
                && (h >> 1) >= 32
                && ((w >> 1) & 3) == 0
                && ((h >> 1) & 3) == 0)
            {
                w >>= 1;
                h >>= 1;
                actualSkip++;
            }

            if (actualSkip > 0)
            {
                var modDesc = *pDesc;
                modDesc.Width = w;
                modDesc.Height = h;
                modDesc.MipLevels = pDesc->MipLevels - (uint)actualSkip;

                var hr = hook!.Original(thisPtr, &modDesc, pInitialData + actualSkip, ppTexture2D);
                if (hr == 0)
                {
                    // Rough VRAM estimate: BCn averages ~1 byte/pixel (0.5 for BC1, 1.0 for BC3/BC5/BC7)
                    var origPixels = (long)pDesc->Width * pDesc->Height;
                    var newPixels = (long)w * h;
                    var saved = Math.Max(0, (origPixels - newPixels) * 4 / 3);
                    Interlocked.Increment(ref downscaledCount);
                    Interlocked.Add(ref estimatedSavedBytes, saved);
                    return 0;
                }
            }
        }

        return hook!.Original(thisPtr, pDesc, pInitialData, ppTexture2D);
    }

    public void Dispose()
    {
        try
        {
            hook?.Dispose();
            hook = null;
        }
        catch { }
    }
}
