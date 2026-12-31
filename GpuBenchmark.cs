using System.Diagnostics;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace SystemMania;

public record GpuAdapter(int Index, string Name, long DedicatedMemory)
{
    public string Display => DedicatedMemory > 0 ? $"{Name}  ({DedicatedMemory / 1e9:0.#} GB)" : Name;
    public override string ToString() => Display;
}

/// <summary>
/// GPU benchmark: draws a demanding ray-marched scene off screen with Direct3D 11, waiting for
/// each frame to finish, and counts how many frames the graphics processor completes per second.
/// Nothing is shown on screen, so the monitor's refresh rate does not limit the result.
/// </summary>
public static class GpuBenchmark
{
    private const int Width = 1920, Height = 1080;
    private const double WarmUpSeconds = 3, WindowSeconds = 2;
    private const int Windows = 4;
    /// <summary>Frames per second that score 1000.</summary>
    private const double ReferenceFps = 40;

    /// <summary>Real graphics adapters in this PC, most video memory first.</summary>
    public static List<GpuAdapter> Adapters()
    {
        var list = new List<GpuAdapter>();
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1? adapter).Success && adapter != null; i++)
            {
                using (adapter)
                {
                    var d = adapter.Description1;
                    if ((d.Flags & AdapterFlags.Software) != 0) continue;
                    if (list.Any(a => a.Name == d.Description)) continue;
                    list.Add(new GpuAdapter((int)i, d.Description, (long)(ulong)d.DedicatedVideoMemory));
                }
            }
        }
        catch (Exception) { }
        return list.OrderByDescending(a => a.DedicatedMemory).ToList();
    }

    public static void Run(BenchmarkRun run, GpuAdapter choice, Action<string, double> progress, CancellationToken cancel)
    {
        progress($"GPU: preparing {choice.Name}", 0);
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        factory.EnumAdapters1((uint)choice.Index, out IDXGIAdapter1? adapter).CheckError();
        using var _ = adapter;

        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.None,
            new[] { FeatureLevel.Level_11_0 }, out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
        using var d = device!;
        using var ctx = context!;

        using var target = d.CreateTexture2D(new Texture2DDescription
        {
            Width = Width, Height = Height, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget,
        });
        using var view = d.CreateRenderTargetView(target);
        // Reading one pixel back after each frame makes the program wait until the frame is really drawn.
        using var probe = d.CreateTexture2D(new Texture2DDescription
        {
            Width = 1, Height = 1, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging,
            CPUAccessFlags = CpuAccessFlags.Read,
        });

        using var vertexShader = d.CreateVertexShader(Compiler.Compile(Shader, "VS", "benchmark.hlsl", "vs_5_0").Span);
        using var pixelShader = d.CreatePixelShader(Compiler.Compile(Shader, "PS", "benchmark.hlsl", "ps_5_0").Span);

        ctx.OMSetRenderTargets(view);
        ctx.RSSetViewport(0, 0, Width, Height);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(vertexShader);
        ctx.PSSetShader(pixelShader);

        void Frame()
        {
            ctx.Draw(3, 0);
            ctx.CopySubresourceRegion(probe, 0, 0, 0, 0, target, 0, new Vortice.Mathematics.Box(Width / 2, Height / 2, 0, Width / 2 + 1, Height / 2 + 1, 1));
            ctx.Map(probe, 0, MapMode.Read);
            ctx.Unmap(probe, 0);
        }

        double total = WarmUpSeconds + Windows * WindowSeconds;
        var overall = Stopwatch.StartNew();
        double Measure(double seconds)
        {
            int frames = 0;
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                cancel.ThrowIfCancellationRequested();
                Frame();
                frames++;
                progress($"GPU: drawing on {choice.Name}", overall.Elapsed.TotalSeconds / total);
            }
            return frames / clock.Elapsed.TotalSeconds;
        }

        // A graphics processor that was idle (a laptop's second one may even be switched off)
        // takes a few seconds to reach full speed, so that time is not counted. The result is the
        // middle of several short measurements, which a brief interruption cannot shift.
        // NVIDIA graphics say how much power they draw and whether heat is holding them back,
        // which explains most differences between one run and the next.
        IntPtr nvidia = Nvml.Start() ? Nvml.Find(choice.Name) : IntPtr.Zero;
        var readings = new List<GpuReading>();
        Measure(WarmUpSeconds);
        var rates = Enumerable.Range(0, Windows).Select(_ =>
        {
            double rate = Measure(WindowSeconds);
            if (nvidia != IntPtr.Zero)
            {
                var reading = new GpuReading();
                Nvml.Fill(nvidia, reading);
                readings.Add(reading);
            }
            return rate;
        }).OrderBy(r => r).ToList();
        if (readings.Count > 0)
        {
            if (readings.Any(r => r.Watts != null)) run.Details[Detective.GpuPower] = Math.Round(readings.Where(r => r.Watts != null).Average(r => r.Watts!.Value));
            if (readings[^1].TempC is double temp) run.Details[Detective.GpuTemp] = temp;
            if (readings.Any(r => r.ReportsLimits)) run.Details[Detective.GpuHeat] = readings.Any(r => (r.Limits & Nvml.Heat) != 0) ? 1 : 0;
        }
        double fps = (rates[Windows / 2 - 1] + rates[Windows / 2]) / 2;
        run.Details["GPU slowest measurement (fps)"] = rates[0];
        run.Details["GPU fastest measurement (fps)"] = rates[^1];

        run.GpuName = choice.Name;
        run.GpuDriver = Benchmarks.GpuDriverVersion(choice.Name);
        run.Details["GPU frames per second (1080p ray-marched scene)"] = fps;
        run.Gpu = 1000 * fps / ReferenceFps;
    }

    /// <summary>A full-screen triangle, and a pixel shader that ray-marches a repeating fractal with soft shadows.</summary>
    private const string Shader = @"
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

VSOut VS(uint id : SV_VertexID)
{
    VSOut o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

float map(float3 p)
{
    float3 q = p;
    float scale = 1.0;
    float d = 1e9;
    for (int i = 0; i < 7; i++)
    {
        q = abs(frac(q * 0.5 + 0.5) * 2.0 - 1.0);
        float k = 1.35 / clamp(dot(q, q), 0.12, 1.0);
        q *= k;
        scale *= k;
        d = min(d, (length(q.xy) - 0.08) / scale);
    }
    return min(d, p.y + 1.2);
}

float3 normalAt(float3 p)
{
    float2 e = float2(0.0015, 0);
    return normalize(float3(map(p + e.xyy) - map(p - e.xyy), map(p + e.yxy) - map(p - e.yxy), map(p + e.yyx) - map(p - e.yyx)));
}

float4 PS(VSOut i) : SV_Target
{
    float2 uv = (i.uv - 0.5) * float2(1920.0 / 1080.0, 1.0);
    float3 ro = float3(0.3, 0.2, -3.2);
    float3 rd = normalize(float3(uv, 1.4));
    float t = 0.0;
    int steps = 0;
    for (int s = 0; s < 160; s++)
    {
        float dist = map(ro + rd * t);
        if (dist < 0.0006 * t || t > 30.0) break;
        t += dist * 0.7;
        steps++;
    }
    float3 col = float3(0.02, 0.03, 0.06);
    if (t < 30.0)
    {
        float3 p = ro + rd * t;
        float3 n = normalAt(p);
        float3 l = normalize(float3(0.6, 0.8, -0.5));
        float shade = 1.0;
        float st = 0.02;
        for (int k = 0; k < 48; k++)
        {
            float h = map(p + l * st);
            shade = min(shade, 10.0 * h / st);
            st += clamp(h, 0.01, 0.2);
            if (shade < 0.001 || st > 6.0) break;
        }
        float diff = saturate(dot(n, l)) * saturate(shade);
        col = float3(0.25, 0.55, 1.0) * diff + float3(0.03, 0.05, 0.1) + steps * 0.002;
    }
    return float4(col, 1);
}";
}
