#include <memory>
#include <d3d11.h>
#include <dwmapi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <windows.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
using namespace winrt;
using namespace winrt::Windows::Graphics;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;
struct Pipeline
{
    com_ptr<ID3D11Device> dev;
    com_ptr<ID3D11DeviceContext> ctx;
    com_ptr<ID3D11Texture2D> stage;
    GraphicsCaptureItem item{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession sess{nullptr};
    HWND hwnd{};
    std::shared_ptr<winrt::handle> arrived =
        std::make_shared<winrt::handle>(CreateEvent(nullptr, FALSE, FALSE, nullptr));
    int sw = 0, sh = 0;
    Pipeline(HWND h) : hwnd(h)
    {
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                                        nullptr, 0, D3D11_SDK_VERSION, dev.put(), nullptr, ctx.put()));
        com_ptr<::IInspectable> obj;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dev.as<IDXGIDevice>().get(), obj.put()));
        auto fact = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        check_hresult(fact->CreateForWindow(h, guid_of<GraphicsCaptureItem>(), put_abi(item)));
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(
            obj.as<IDirect3DDevice>(), DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, item.Size());
        sess = pool.CreateCaptureSession(item);
        sess.IsCursorCaptureEnabled(false);
        if (auto options = sess.try_as<IGraphicsCaptureSession5>())
            options.MinUpdateInterval(std::chrono::milliseconds(1));
        if (!*arrived)
            throw_last_error();
        pool.FrameArrived([signal = arrived](auto const &, auto const &) noexcept { SetEvent(signal->get()); });
        sess.StartCapture();
    }
    ~Pipeline()
    {
        try
        {
            sess.Close();
            pool.Close();
        }
        catch (...)
        {
        }
    }
    int read(RECT bounds, RECT crop, BYTE *dest, LONGLONG start)
    {
        int x = crop.left, y = crop.top, w = crop.right - x, h = crop.bottom - y;
        auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(34);
        Direct3D11CaptureFrame f{nullptr};
        do
        {
            f = pool.TryGetNextFrame();
            if (f && f.SystemRelativeTime().count() >= start)
                break;
            if (f)
            {
                f = nullptr;
                continue;
            }
            auto left = std::chrono::ceil<std::chrono::milliseconds>(deadline - std::chrono::steady_clock::now());
            if (left.count() <= 0 || WaitForSingleObject(arrived->get(), DWORD(left.count())) != WAIT_OBJECT_0)
                return -1;
        } while (std::chrono::steady_clock::now() < deadline);
        if (!f)
            return -1;
        RECT r, b;
        if (!GetWindowRect(hwnd, &r) || FAILED(DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, &b, sizeof b)))
            return -2;
        if (!EqualRect(&bounds, &r) || IsIconic(hwnd))
            return -2;
        auto s = f.ContentSize();
        if (s.Width == b.right - b.left && s.Height == b.bottom - b.top)
        {
            x += r.left - b.left;
            y += r.top - b.top;
        }
        else if (s.Width != r.right - r.left || s.Height != r.bottom - r.top)
            return -3;
        if (x < 0 || y < 0 || x + w > s.Width || y + h > s.Height)
            return -4;
        auto access = f.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> tex;
        check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D), tex.put_void()));
        D3D11_TEXTURE2D_DESC desc;
        tex->GetDesc(&desc);
        if (s.Width != int(desc.Width) || s.Height != int(desc.Height) || desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM)
            return -5;
        if (!stage || sw != w || sh != h)
        {
            desc.Width = w;
            desc.Height = h;
            desc.Usage = D3D11_USAGE_STAGING;
            desc.BindFlags = 0;
            desc.MiscFlags = 0;
            desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            stage = nullptr;
            check_hresult(dev->CreateTexture2D(&desc, nullptr, stage.put()));
            sw = w;
            sh = h;
        }
        D3D11_BOX box{UINT(x), UINT(y), 0, UINT(x + w), UINT(y + h), 1};
        ctx->CopySubresourceRegion(stage.get(), 0, 0, 0, 0, tex.get(), 0, &box);
        D3D11_MAPPED_SUBRESOURCE m;
        check_hresult(ctx->Map(stage.get(), 0, D3D11_MAP_READ, 0, &m));
        bool opaque = true;
        for (int i = 0; i < h; i++)
        {
            auto row = (BYTE *)m.pData + i * m.RowPitch;
            for (int j = 3; j < w * 4; j += 4)
                if (row[j] != 255)
                {
                    opaque = false;
                    break;
                }
            if (!opaque)
                break;
            memcpy(dest + i * w * 4, row, w * 4);
        }
        ctx->Unmap(stage.get(), 0);
        return opaque ? 0 : -6;
    }
};

// Calls, including idle release, are serialized by the worker.
static Pipeline *current = nullptr;
extern "C" __declspec(dllexport) void CloseGpu() noexcept
{
    delete current;
    current = nullptr;
}
extern "C" __declspec(dllexport) int StartGpu(HWND hwnd) noexcept
{
    CloseGpu();
    try
    {
        if (!GraphicsCaptureSession::IsSupported())
            return -7;
        current = new Pipeline(hwnd);
        return 0;
    }
    catch (...)
    {
        return to_hresult();
    }
}
extern "C" __declspec(dllexport) int CaptureRegion(HWND hwnd, RECT bounds, RECT crop, BYTE *dest,
                                                   LONGLONG ticks) noexcept
{
    try
    {
        if (!current || current->hwnd != hwnd)
            return -7;
        LARGE_INTEGER frequency;
        QueryPerformanceFrequency(&frequency);
        LONGLONG start =
            ticks / frequency.QuadPart * 10000000 + (ticks % frequency.QuadPart) * 10000000 / frequency.QuadPart;
        int result = current->read(bounds, crop, dest, start);
        if (result && result != -1)
            CloseGpu();
        return result;
    }
    catch (...)
    {
        CloseGpu();
        return to_hresult();
    }
}
