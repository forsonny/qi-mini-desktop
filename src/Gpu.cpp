#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <d3d11.h>
#include <dwmapi.h>
#include <robuffer.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <windows.h>
#include <uiautomation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Globalization.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <winrt/Windows.Graphics.Imaging.h>
#include <winrt/Windows.Media.Ocr.h>
#include <winrt/Windows.Storage.Streams.h>
using namespace winrt;
using namespace winrt::Windows::Graphics;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

struct FrameState
{
    std::mutex mtx;
    Direct3D11CaptureFrame frame{nullptr};
    winrt::handle arrived{CreateEvent(nullptr, FALSE, FALSE, nullptr)};
    bool closed = false;
};

struct Pipeline
{
    com_ptr<ID3D11Device> dev;
    com_ptr<ID3D11DeviceContext> ctx;
    com_ptr<ID3D11Texture2D> stage;
    GraphicsCaptureItem item{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession sess{nullptr};
    winrt::event_token arrivedToken{};
    HWND hwnd{};
    std::shared_ptr<FrameState> state = std::make_shared<FrameState>();
    int sw = 0, sh = 0;
    Pipeline(HWND h) : hwnd(h)
    {
        if (!state->arrived)
            throw_last_error();
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                                        nullptr, 0, D3D11_SDK_VERSION, dev.put(), nullptr, ctx.put()));
        com_ptr<::IInspectable> obj;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dev.as<IDXGIDevice>().get(), obj.put()));
        auto fact = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        check_hresult(fact->CreateForWindow(h, guid_of<GraphicsCaptureItem>(), put_abi(item)));
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(
            obj.as<IDirect3DDevice>(), DirectXPixelFormat::B8G8R8A8UIntNormalized, 3, item.Size());
        sess = pool.CreateCaptureSession(item);
        sess.IsCursorCaptureEnabled(false);
        try
        {
            if (auto border = sess.try_as<IGraphicsCaptureSession3>())
                border.IsBorderRequired(false);
        }
        catch (...)
        {
        }
        if (auto options = sess.try_as<IGraphicsCaptureSession5>())
            options.MinUpdateInterval(std::chrono::milliseconds(1));
        arrivedToken = pool.FrameArrived([st = state](Direct3D11CaptureFramePool const &sender, auto const &) noexcept {
            try
            {
                Direct3D11CaptureFrame newest{nullptr};
                while (auto next = sender.TryGetNextFrame())
                    newest = std::move(next);
                if (!newest)
                    return;
                std::lock_guard<std::mutex> lock(st->mtx);
                if (st->closed)
                    return;
                st->frame = std::move(newest);
                SetEvent(st->arrived.get());
            }
            catch (...)
            {
            }
        });
        sess.StartCapture();
    }
    ~Pipeline()
    {
        try
        {
            if (pool && arrivedToken.value)
                pool.FrameArrived(arrivedToken);
        }
        catch (...)
        {
        }
        {
            std::lock_guard<std::mutex> lock(state->mtx);
            state->closed = true;
            state->frame = nullptr;
        }
        try
        {
            sess.Close();
            pool.Close();
        }
        catch (...)
        {
        }
    }
    Direct3D11CaptureFrame snapshotLatest()
    {
        Direct3D11CaptureFrame drained{nullptr};
        while (auto next = pool.TryGetNextFrame())
            drained = std::move(next);
        std::lock_guard<std::mutex> lock(state->mtx);
        if (drained)
            state->frame = std::move(drained);
        return state->frame;
    }
    int read(RECT bounds, RECT crop, BYTE *dest, LONGLONG start, int flags)
    {
        bool requireFresh = (flags & 1) != 0;
        bool allowAlpha = (flags & 2) != 0;
        bool skipWaitIfCached = (flags & 4) != 0;
        bool clampFull = (flags & 8) != 0;
        int x = crop.left, y = crop.top, w = crop.right - x, h = crop.bottom - y;
        Direct3D11CaptureFrame f = snapshotLatest();
        if (!f || (!skipWaitIfCached && f.SystemRelativeTime().count() < start))
        {
            int waitMs = (requireFresh || !f) ? 34 : 16;
            auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(waitMs);
            while (std::chrono::steady_clock::now() < deadline)
            {
                auto left = std::chrono::ceil<std::chrono::milliseconds>(deadline - std::chrono::steady_clock::now());
                if (left.count() <= 0)
                    break;
                if (WaitForSingleObject(state->arrived.get(), DWORD(left.count())) != WAIT_OBJECT_0)
                    break;
                f = snapshotLatest();
                if (f && f.SystemRelativeTime().count() >= start)
                    break;
            }
        }
        if (!f)
            return -1;
        if (requireFresh && f.SystemRelativeTime().count() < start)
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
        int dstX = 0, dstY = 0, copyW = w, copyH = h;
        if (x < 0 || y < 0 || x + w > s.Width || y + h > s.Height)
        {
            if (!clampFull)
                return -4;
            int sx0 = std::max(0, x), sy0 = std::max(0, y);
            int sx1 = std::min(s.Width, x + w), sy1 = std::min(s.Height, y + h);
            if (sx1 <= sx0 || sy1 <= sy0)
                return -4;
            dstX = sx0 - x;
            dstY = sy0 - y;
            x = sx0;
            y = sy0;
            copyW = sx1 - sx0;
            copyH = sy1 - sy0;
            memset(dest, 0, size_t(w) * size_t(h) * 4u);
            if (allowAlpha)
            {
                uint64_t *qdest = (uint64_t *)dest;
                size_t totalQ = (size_t(w) * size_t(h) * 4u) >> 3;
                for (size_t q = 0; q < totalQ; q++)
                    qdest[q] = 0xFF000000FF000000ULL;
                for (size_t k = (totalQ << 3) + 3; k < size_t(w) * size_t(h) * 4u; k += 4)
                    dest[k] = 255;
            }
        }
        auto access = f.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> tex;
        check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D), tex.put_void()));
        D3D11_TEXTURE2D_DESC desc;
        tex->GetDesc(&desc);
        if (s.Width != int(desc.Width) || s.Height != int(desc.Height) || desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM)
            return -5;
        if (!stage || sw != copyW || sh != copyH)
        {
            desc.Width = copyW;
            desc.Height = copyH;
            desc.Usage = D3D11_USAGE_STAGING;
            desc.BindFlags = 0;
            desc.MiscFlags = 0;
            desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            stage = nullptr;
            check_hresult(dev->CreateTexture2D(&desc, nullptr, stage.put()));
            sw = copyW;
            sh = copyH;
        }
        D3D11_BOX box{UINT(x), UINT(y), 0, UINT(x + copyW), UINT(y + copyH), 1};
        ctx->CopySubresourceRegion(stage.get(), 0, 0, 0, 0, tex.get(), 0, &box);
        D3D11_MAPPED_SUBRESOURCE m;
        check_hresult(ctx->Map(stage.get(), 0, D3D11_MAP_READ, 0, &m));
        bool opaque = true;
        int copyBytes = copyW * 4;
        int dstStride = w * 4;
        for (int i = 0; i < copyH; i++)
        {
            auto row = (const BYTE *)m.pData + i * m.RowPitch;
            auto out = dest + (dstY + i) * dstStride + dstX * 4;
            if (!allowAlpha)
            {
                const uint64_t *qrow = (const uint64_t *)row;
                int qcount = copyBytes >> 3;
                for (int q = 0; q < qcount; q++)
                {
                    if ((qrow[q] & 0xFF000000FF000000ULL) != 0xFF000000FF000000ULL)
                    {
                        opaque = false;
                        break;
                    }
                }
                if (!opaque)
                    break;
                for (int j = qcount << 3; j + 3 < copyBytes; j += 4)
                    if (row[j + 3] != 255)
                    {
                        opaque = false;
                        break;
                    }
                if (!opaque)
                    break;
                memcpy(out, row, copyBytes);
            }
            else
            {
                memcpy(out, row, copyBytes);
                uint64_t *qout = (uint64_t *)out;
                int qcount = copyBytes >> 3;
                for (int q = 0; q < qcount; q++)
                    qout[q] |= 0xFF000000FF000000ULL;
                for (int j = (qcount << 3) + 3; j < copyBytes; j += 4)
                    out[j] = 255;
            }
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
extern "C" __declspec(dllexport) int CaptureRegionEx(HWND hwnd, RECT bounds, RECT crop, BYTE *dest,
                                                     LONGLONG ticks, int flags) noexcept
{
    try
    {
        if (!current || current->hwnd != hwnd)
            return -7;
        LARGE_INTEGER frequency;
        QueryPerformanceFrequency(&frequency);
        LONGLONG start =
            ticks / frequency.QuadPart * 10000000 + (ticks % frequency.QuadPart) * 10000000 / frequency.QuadPart;
        int result = current->read(bounds, crop, dest, start, flags);
        if (result && result != -1 && result != -6)
            CloseGpu();
        return result;
    }
    catch (...)
    {
        CloseGpu();
        return to_hresult();
    }
}
extern "C" __declspec(dllexport) int CaptureRegion(HWND hwnd, RECT bounds, RECT crop, BYTE *dest,
                                                   LONGLONG ticks) noexcept
{
    return CaptureRegionEx(hwnd, bounds, crop, dest, ticks, 0);
}

// Built-in Windows WinRT OCR on a BGRA32 pixel buffer.
// Output format: one word per line "<lineIndex>\t<x>,<y>,<w>,<h>\t<text>\n".
extern "C" __declspec(dllexport) int OcrBgra(const BYTE *pixels, int width, int height, wchar_t *outBuf,
                                             int outChars) noexcept
{
    if (!pixels || width <= 0 || height <= 0 || width > 16384 || height > 16384 || !outBuf || outChars <= 1)
        return -3;
    int status = -1;
    std::wstring formatted;
    std::thread worker([&]() noexcept {
        try
        {
            winrt::init_apartment(winrt::apartment_type::multi_threaded);
            using namespace winrt::Windows::Graphics::Imaging;
            using namespace winrt::Windows::Media::Ocr;
            using namespace winrt::Windows::Storage::Streams;
            auto engine = OcrEngine::TryCreateFromUserProfileLanguages();
            if (!engine)
                engine = OcrEngine::TryCreateFromLanguage(winrt::Windows::Globalization::Language(L"en-US"));
            if (!engine)
            {
                status = -1;
                winrt::uninit_apartment();
                return;
            }
            uint32_t byteLen = uint32_t(width) * uint32_t(height) * 4u;
            Buffer buf(byteLen);
            buf.Length(byteLen);
            BYTE *dst = nullptr;
            check_hresult(buf.as<::Windows::Storage::Streams::IBufferByteAccess>()->Buffer(&dst));
            memcpy(dst, pixels, byteLen);
            auto sb = SoftwareBitmap::CreateCopyFromBuffer(buf, BitmapPixelFormat::Bgra8, width, height,
                                                           BitmapAlphaMode::Ignore);
            auto result = engine.RecognizeAsync(sb).get();
            int lineIndex = 0;
            int wordsWritten = 0;
            for (auto const &line : result.Lines())
            {
                for (auto const &word : line.Words())
                {
                    if (wordsWritten >= 500)
                        break;
                    auto r = word.BoundingRect();
                    int rx = std::max(0, int(std::lround(r.X)));
                    int ry = std::max(0, int(std::lround(r.Y)));
                    int rw = std::max(1, int(std::lround(r.Width)));
                    int rh = std::max(1, int(std::lround(r.Height)));
                    std::wstring text(word.Text());
                    for (wchar_t &ch : text)
                        if (ch == L'\r' || ch == L'\n' || ch == L'\t')
                            ch = L' ';
                    std::wstring entry = std::to_wstring(lineIndex) + L"\t" + std::to_wstring(rx) + L"," +
                                         std::to_wstring(ry) + L"," + std::to_wstring(rw) + L"," +
                                         std::to_wstring(rh) + L"\t" + text + L"\n";
                    if (int(formatted.size() + entry.size()) >= outChars)
                        break;
                    formatted += entry;
                    wordsWritten++;
                }
                lineIndex++;
                if (wordsWritten >= 500)
                    break;
            }
            status = int(formatted.size());
            winrt::uninit_apartment();
        }
        catch (...)
        {
            status = -4;
            try
            {
                winrt::uninit_apartment();
            }
            catch (...)
            {
            }
        }
    });
    worker.join();
    if (status < 0)
        return status;
    memcpy(outBuf, formatted.c_str(), size_t(status) * sizeof(wchar_t));
    outBuf[status] = L'\0';
    return status;
}

// Fast native UIA3 password-field check (CUIAutomation8).
// Returns 1 if password element found, 0 if none found, -1 on error (caller should fallback).
static std::mutex uiaMtx;
static IUIAutomation *gUia = nullptr;
static IUIAutomationCondition *gPwCond = nullptr;
static HWND gUiaHwnd = nullptr;
static IUIAutomationElement *gUiaRoot = nullptr;

extern "C" __declspec(dllexport) int UiaHasPassword(HWND hwnd) noexcept
{
    if (!hwnd)
        return -1;
    std::lock_guard<std::mutex> lock(uiaMtx);
    try
    {
        if (!gUia)
        {
            HRESULT hr = CoCreateInstance(CLSID_CUIAutomation8, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&gUia));
            if (FAILED(hr))
                hr = CoCreateInstance(CLSID_CUIAutomation, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&gUia));
            if (FAILED(hr) || !gUia)
                return -1;
            VARIANT vTrue;
            VariantInit(&vTrue);
            vTrue.vt = VT_BOOL;
            vTrue.boolVal = VARIANT_TRUE;
            if (FAILED(gUia->CreatePropertyCondition(UIA_IsPasswordPropertyId, vTrue, &gPwCond)) || !gPwCond)
                return -1;
        }
        if (gUiaHwnd != hwnd || !gUiaRoot)
        {
            if (gUiaRoot)
            {
                gUiaRoot->Release();
                gUiaRoot = nullptr;
            }
            gUiaHwnd = nullptr;
            if (FAILED(gUia->ElementFromHandle(hwnd, &gUiaRoot)) || !gUiaRoot)
                return -1;
            gUiaHwnd = hwnd;
        }
        IUIAutomationElement *found = nullptr;
        HRESULT hr = gUiaRoot->FindFirst(TreeScope_Descendants, gPwCond, &found);
        if (FAILED(hr))
        {
            gUiaRoot->Release();
            gUiaRoot = nullptr;
            gUiaHwnd = nullptr;
            return -1;
        }
        if (found)
        {
            found->Release();
            return 1;
        }
        return 0;
    }
    catch (...)
    {
        return -1;
    }
}
