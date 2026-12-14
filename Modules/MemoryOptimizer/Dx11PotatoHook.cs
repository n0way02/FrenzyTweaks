using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;

namespace FrenzyTweaks.Modules.MemoryOptimizer;

/// <summary>
/// Instant DirectX 11 "PS1 Smooth / Potato Map" hook via ID3D11DeviceContext::PSSetSamplers (vtable slot 10).
/// Clones each non-comparison game sampler with high MinLOD + MipLODBias (1..4 intensity) while preserving
/// exact AddressU/V/W and BorderColor. Because FFXIV UI/fonts/icons have MipLevels == 1, the GPU clamps their
/// LOD to 0 automatically — keeping UI 100% crisp while turning all 3D terrain, maps, walls, and gear smooth
/// instantaneously on toggle with zero zone reload needed!
/// </summary>
public sealed unsafe class Dx11PotatoHook : IDisposable
{
    private const uint D3D11FilterMinMagMipPoint = 0x0;
    private const uint D3D11FilterMinMagMipLinear = 0x15;
    private const uint D3D11FilterComparisonMin = 0x80;

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11SamplerDesc
    {
        public uint Filter;
        public uint AddressU;
        public uint AddressV;
        public uint AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy;
        public uint ComparisonFunc;
        public float BorderColor0;
        public float BorderColor1;
        public float BorderColor2;
        public float BorderColor3;
        public float MinLOD;
        public float MaxLOD;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetImmediateContextDelegate(nint devicePtr, out nint ppImmediateContext);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateSamplerStateDelegate(nint devicePtr, D3D11SamplerDesc* pSamplerDesc, out nint ppSamplerState);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetSamplerDescDelegate(nint samplerPtr, out D3D11SamplerDesc pDesc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDelegate(nint unknownPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void PsSetSamplersDelegate(nint contextPtr, uint startSlot, uint numSamplers, nint* ppSamplers);

    private readonly MemoryOptimizerConfig cfg;
    private readonly ConcurrentDictionary<(nint OrigSampler, int Level), nint> samplerCache = new();

    private nint d3d11DevicePtr;
    private nint immediateContextPtr;
    private Hook<PsSetSamplersDelegate>? psSetSamplersHook;
    private bool initAttempted;
    private long interceptedCalls;

    public bool IsHooked => psSetSamplersHook != null && psSetSamplersHook.IsEnabled;
    public int CachedPotatoSamplers => samplerCache.Count;
    public long InterceptedCalls => Interlocked.Read(ref interceptedCalls);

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
        if (psSetSamplersHook != null)
        {
            if (!psSetSamplersHook.IsEnabled) psSetSamplersHook.Enable();
            return;
        }

        if (initAttempted) return;
        initAttempted = true;

        try
        {
            var gfxDevice = Device.Instance();
            if (gfxDevice == null) return;

            d3d11DevicePtr = (nint)gfxDevice->D3D11Forwarder;
            if (d3d11DevicePtr == nint.Zero) return;

            var devVtable = *(nint*)d3d11DevicePtr;
            if (devVtable == nint.Zero) return;

            // ID3D11Device::GetImmediateContext is vtable slot 40
            var getCtxPtr = *((nint*)devVtable + 40);
            var getCtx = Marshal.GetDelegateForFunctionPointer<GetImmediateContextDelegate>(getCtxPtr);
            getCtx(d3d11DevicePtr, out immediateContextPtr);
            if (immediateContextPtr == nint.Zero) return;

            var ctxVtable = *(nint*)immediateContextPtr;
            if (ctxVtable == nint.Zero) return;

            // ID3D11DeviceContext::PSSetSamplers is vtable slot 10
            var psSetSamplersPtr = *((nint*)ctxVtable + 10);
            if (psSetSamplersPtr == nint.Zero) return;

            psSetSamplersHook = Plugin.GameInteropProvider.HookFromAddress<PsSetSamplersDelegate>(psSetSamplersPtr, DetourPsSetSamplers);
            psSetSamplersHook.Enable();
            Plugin.Log.Info($"[MemoryOptimizer] DX11 Instant Potato Sampler hook enabled at 0x{psSetSamplersPtr:X}.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[MemoryOptimizer] Failed to initialize DX11 PSSetSamplers hook.");
        }
    }

    private void Disable()
    {
        if (psSetSamplersHook != null && psSetSamplersHook.IsEnabled)
        {
            psSetSamplersHook.Disable();
            Plugin.Log.Info("[MemoryOptimizer] DX11 Instant Potato Sampler hook disabled.");
        }
    }

    private void DetourPsSetSamplers(nint contextPtr, uint startSlot, uint numSamplers, nint* ppSamplers)
    {
        if (!cfg.PotatoTexturesEnabled || ppSamplers == null || numSamplers == 0 || numSamplers > 16)
        {
            psSetSamplersHook!.Original(contextPtr, startSlot, numSamplers, ppSamplers);
            return;
        }

        var level = Math.Clamp(cfg.PotatoTextureMipSkip, 1, 4);
        var modified = stackalloc nint[(int)numSamplers];
        var anyChanged = false;

        for (var i = 0; i < (int)numSamplers; i++)
        {
            var orig = ppSamplers[i];
            if (orig == nint.Zero)
            {
                modified[i] = nint.Zero;
                continue;
            }

            var replacement = GetOrCreatePotatoSampler(orig, level);
            modified[i] = replacement != nint.Zero ? replacement : orig;
            if (modified[i] != orig) anyChanged = true;
        }

        if (anyChanged)
            Interlocked.Increment(ref interceptedCalls);

        psSetSamplersHook!.Original(contextPtr, startSlot, numSamplers, anyChanged ? modified : ppSamplers);
    }

    private nint GetOrCreatePotatoSampler(nint origSampler, int level)
    {
        var key = (origSampler, level);
        if (samplerCache.TryGetValue(key, out var cached))
            return cached;

        try
        {
            // ID3D11SamplerState::GetDesc is vtable slot 7: IUnknown(3) + ID3D11DeviceChild(4) = 7
            var sampVtable = *(nint*)origSampler;
            if (sampVtable == nint.Zero) return nint.Zero;

            var getDesc = Marshal.GetDelegateForFunctionPointer<GetSamplerDescDelegate>(*((nint*)sampVtable + 7));
            getDesc(origSampler, out var desc);

            // Never modify shadow comparison samplers (prevents shadow artifacts)
            if (desc.Filter >= D3D11FilterComparisonMin)
            {
                samplerCache[key] = nint.Zero;
                return nint.Zero;
            }

            // Apply Potato LOD bias & MinLOD (UI textures have MipLevels=1 so GPU clamps them to 0 = sharp!)
            desc.MaxAnisotropy = 1;
            switch (level)
            {
                case 1:
                    desc.Filter = D3D11FilterMinMagMipLinear;
                    desc.MipLODBias = 2.5f;
                    desc.MinLOD = 2.0f;
                    break;
                case 2:
                    desc.Filter = D3D11FilterMinMagMipLinear;
                    desc.MipLODBias = 4.5f;
                    desc.MinLOD = 3.5f;
                    break;
                case 3:
                    desc.Filter = D3D11FilterMinMagMipLinear;
                    desc.MipLODBias = 7.5f;
                    desc.MinLOD = 5.0f;
                    break;
                default:
                    desc.Filter = D3D11FilterMinMagMipPoint;
                    desc.MipLODBias = 12.0f;
                    desc.MinLOD = 7.0f;
                    break;
            }

            // ID3D11Device::CreateSamplerState is vtable slot 23
            var devVtable = *(nint*)d3d11DevicePtr;
            var createSamp = Marshal.GetDelegateForFunctionPointer<CreateSamplerStateDelegate>(*((nint*)devVtable + 23));
            if (createSamp(d3d11DevicePtr, &desc, out var newSampler) == 0 && newSampler != nint.Zero)
            {
                samplerCache[key] = newSampler;
                return newSampler;
            }
        }
        catch { }

        samplerCache[key] = nint.Zero;
        return nint.Zero;
    }

    public void Dispose()
    {
        try
        {
            psSetSamplersHook?.Dispose();
            psSetSamplersHook = null;

            foreach (var kv in samplerCache)
            {
                if (kv.Value != nint.Zero)
                {
                    var vt = *(nint*)kv.Value;
                    if (vt != nint.Zero)
                        Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(*((nint*)vt + 2))(kv.Value);
                }
            }
            samplerCache.Clear();

            if (immediateContextPtr != nint.Zero)
            {
                var vt = *(nint*)immediateContextPtr;
                if (vt != nint.Zero)
                    Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(*((nint*)vt + 2))(immediateContextPtr);
                immediateContextPtr = nint.Zero;
            }
        }
        catch { }
    }
}
