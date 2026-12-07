// Exercises the production HLSL on the D3D11 software rasterizer, without desktop capture.
// Build from an x64 Visual Studio developer prompt:
//   cl /nologo /EHsc /std:c++17 /W4 windows-shader-reflection.cpp /link d3d11.lib d3dcompiler.lib
// Run from the WaterRipple directory: windows-shader-reflection.exe Shaders\Ripple.hlsl
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <array>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

using Microsoft::WRL::ComPtr;
constexpr UINT Size = 256;

static void Check(bool ok, const char* message)
{
    if (!ok) { std::fprintf(stderr, "FAIL: %s\n", message); std::exit(1); }
}

static ComPtr<ID3DBlob> Compile(const wchar_t* path, const char* entry, const char* target)
{
    ComPtr<ID3DBlob> code, errors;
    HRESULT result = D3DCompileFromFile(path, nullptr, D3D_COMPILE_STANDARD_FILE_INCLUDE,
        entry, target, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &errors);
    if (FAILED(result) && errors) std::fprintf(stderr, "%s\n", static_cast<const char*>(errors->GetBufferPointer()));
    Check(SUCCEEDED(result), "compile production shader");
    return code;
}

struct Constants
{
    float surface[4], timing[4], chromatic[4], filters[4], waves[8][4];
};
static_assert(sizeof(Constants) == 192, "constant buffer layout");

class Renderer
{
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11VertexShader> vertex;
    ComPtr<ID3D11PixelShader> pixel;
    ComPtr<ID3D11Texture2D> output, readback;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11ShaderResourceView> source;
    ComPtr<ID3D11SamplerState> sampler;
    ComPtr<ID3D11Buffer> buffer;
    ComPtr<ID3D11RasterizerState> rasterizer;

public:
    explicit Renderer(const wchar_t* shader)
    {
        D3D_FEATURE_LEVEL feature{};
        Check(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
            D3D11_SDK_VERSION, &device, &feature, &context)), "create WARP device");
        Check(feature >= D3D_FEATURE_LEVEL_11_0, "shader requires feature level 11");
        auto vs = Compile(shader, "VSMain", "vs_5_0");
        auto ps = Compile(shader, "PSMain", "ps_5_0");
        Check(SUCCEEDED(device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &vertex)), "create vertex shader");
        Check(SUCCEEDED(device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), nullptr, &pixel)), "create pixel shader");

        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = desc.Height = Size;
        desc.MipLevels = desc.ArraySize = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_DEFAULT;
        desc.BindFlags = D3D11_BIND_RENDER_TARGET;
        Check(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &output)), "create render target");
        Check(SUCCEEDED(device->CreateRenderTargetView(output.Get(), nullptr, &target)), "create target view");
        desc.Usage = D3D11_USAGE_STAGING;
        desc.BindFlags = 0;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        Check(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &readback)), "create readback texture");

        std::vector<unsigned char> image(Size * Size * 4);
        for (UINT y = 0; y < Size; ++y) for (UINT x = 0; x < Size; ++x)
        {
            size_t i = (static_cast<size_t>(y) * Size + x) * 4;
            image[i] = static_cast<unsigned char>(x);
            image[i + 1] = static_cast<unsigned char>(y);
            image[i + 2] = static_cast<unsigned char>((3 * x + 5 * y) % 256);
            image[i + 3] = 255;
        }
        desc.Usage = D3D11_USAGE_IMMUTABLE;
        desc.CPUAccessFlags = 0;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        D3D11_SUBRESOURCE_DATA data{};
        data.pSysMem = image.data(); data.SysMemPitch = Size * 4;
        ComPtr<ID3D11Texture2D> texture;
        Check(SUCCEEDED(device->CreateTexture2D(&desc, &data, &texture)), "create synthetic input");
        Check(SUCCEEDED(device->CreateShaderResourceView(texture.Get(), nullptr, &source)), "create source view");

        D3D11_SAMPLER_DESC sample{};
        sample.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sample.AddressU = sample.AddressV = sample.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        sample.MaxLOD = D3D11_FLOAT32_MAX;
        Check(SUCCEEDED(device->CreateSamplerState(&sample, &sampler)), "create sampler");
        D3D11_BUFFER_DESC cb{};
        cb.ByteWidth = sizeof(Constants); cb.Usage = D3D11_USAGE_DEFAULT; cb.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        Check(SUCCEEDED(device->CreateBuffer(&cb, nullptr, &buffer)), "create constants");
        D3D11_RASTERIZER_DESC raster{};
        raster.FillMode = D3D11_FILL_SOLID; raster.CullMode = D3D11_CULL_NONE; raster.DepthClipEnable = TRUE;
        Check(SUCCEEDED(device->CreateRasterizerState(&raster, &rasterizer)), "create rasterizer");
    }

    std::vector<unsigned char> Draw(float x, float y, float age, float band, bool reflected)
    {
        Constants c{};
        c.surface[0] = c.surface[1] = static_cast<float>(Size);
        c.surface[2] = 80; c.surface[3] = band;
        c.timing[0] = 100; c.timing[1] = 3; c.timing[2] = 1;
        c.filters[3] = reflected ? 1.f : 0.f;
        c.waves[0][0] = x / Size; c.waves[0][1] = y / Size;
        c.waves[0][2] = age; c.waves[0][3] = 1;
        context->UpdateSubresource(buffer.Get(), 0, nullptr, &c, 0, 0);
        ID3D11RenderTargetView* rt = target.Get();
        ID3D11Buffer* cb = buffer.Get();
        ID3D11ShaderResourceView* srv = source.Get();
        ID3D11SamplerState* ss = sampler.Get();
        D3D11_VIEWPORT viewport{};
        viewport.Width = viewport.Height = static_cast<float>(Size); viewport.MaxDepth = 1;
        context->OMSetRenderTargets(1, &rt, nullptr);
        context->RSSetViewports(1, &viewport);
        context->RSSetState(rasterizer.Get());
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vertex.Get(), nullptr, 0);
        context->PSSetShader(pixel.Get(), nullptr, 0);
        context->PSSetConstantBuffers(0, 1, &cb);
        context->PSSetShaderResources(0, 1, &srv);
        context->PSSetSamplers(0, 1, &ss);
        context->Draw(3, 0);
        context->CopyResource(readback.Get(), output.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        Check(SUCCEEDED(context->Map(readback.Get(), 0, D3D11_MAP_READ, 0, &mapped)), "read rendered pixels");
        std::vector<unsigned char> result(Size * Size * 4);
        for (UINT row = 0; row < Size; ++row)
            std::memcpy(result.data() + row * Size * 4,
                static_cast<unsigned char*>(mapped.pData) + row * mapped.RowPitch, Size * 4);
        context->Unmap(readback.Get(), 0);
        return result;
    }
};

static bool Different(const std::vector<unsigned char>& a, const std::vector<unsigned char>& b, int x, int y)
{
    size_t i = (static_cast<size_t>(y) * Size + x) * 4;
    return std::abs(int(a[i]) - int(b[i])) > 1 || std::abs(int(a[i+1]) - int(b[i+1])) > 1 ||
        std::abs(int(a[i+2]) - int(b[i+2])) > 1;
}

int wmain(int argc, wchar_t** argv)
{
    Check(argc == 2, "usage: windows-shader-reflection.exe Shaders\\Ripple.hlsl");
    Renderer renderer(argv[1]);
    // A wave whose band has not reached any edge must be pixel-identical.
    auto before = renderer.Draw(32, 128, .1f, 10, false);
    auto beforeReflected = renderer.Draw(32, 128, .1f, 10, true);
    Check(before == beforeReflected, "reflection appeared before reaching the monitor edge");

    struct Case { const char* name; float x, y; int sampleX, sampleY; };
    constexpr std::array<Case, 4> edges{{
        {"left", 32, 128, 56, 128}, {"right", 224, 128, 200, 128},
        {"top", 128, 32, 128, 56}, {"bottom", 128, 224, 128, 200}
    }};
    for (const auto& item : edges)
    {
        auto off = renderer.Draw(item.x, item.y, .64f, 32, false);
        auto on = renderer.Draw(item.x, item.y, .64f, 32, true);
        if (!Different(off, on, item.sampleX, item.sampleY))
        { std::fprintf(stderr, "FAIL: missing %s reflected front\n", item.name); return 1; }
    }
    constexpr std::array<Case, 4> corners{{
        {"top left", 20, 20, 34, 34}, {"top right", 236, 20, 222, 34},
        {"bottom left", 20, 236, 34, 222}, {"bottom right", 236, 236, 222, 222}
    }};
    for (const auto& item : corners)
    {
        auto off = renderer.Draw(item.x, item.y, .69f, 10, false);
        auto on = renderer.Draw(item.x, item.y, .69f, 10, true);
        if (!Different(off, on, item.sampleX, item.sampleY))
        { std::fprintf(stderr, "FAIL: missing %s corner reflection\n", item.name); return 1; }
    }
    std::puts("PASS production HLSL: no early reflection; four edges and four corners on D3D11 WARP");
    return 0;
}
