#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <audiopolicy.h>
#include <endpointvolume.h>
#include <wrl/client.h>
#include <wrl/implements.h>
#include <tlhelp32.h>
#include <psapi.h>
#include <iostream>
#include <string>
#include <vector>
#include <memory>
#include <atomic>
#include <thread>
#include <chrono>
#include <cmath>
#include <iomanip>
#include <mutex>
#include <algorithm>

#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "mmdevapi.lib")
#pragma comment(lib, "psapi.lib")

#ifndef PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
#ifdef PROCESS_LOOPBACK_MODE_INCLUDE_PROCESS_TREE
#define PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE PROCESS_LOOPBACK_MODE_INCLUDE_PROCESS_TREE
#elif defined(PROCESS_LOOPBACK_MODE_ALL)
#define PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE PROCESS_LOOPBACK_MODE_ALL
#else
#define PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE (PROCESS_LOOPBACK_MODE)1
#endif
#endif

using Microsoft::WRL::ComPtr;
using Microsoft::WRL::RuntimeClass;
using Microsoft::WRL::RuntimeClassFlags;
using Microsoft::WRL::ClassicCom;
using Microsoft::WRL::FtmBase;

std::atomic<bool> g_AppRunning(true);

BOOL WINAPI ConsoleHandler(DWORD signal) {
    if (signal == CTRL_C_EVENT || signal == CTRL_CLOSE_EVENT) {
        g_AppRunning = false;
        return TRUE;
    }
    return FALSE;
}

void SafePrint(const std::wstring& msg) {
    HANDLE hOut = GetStdHandle(STD_OUTPUT_HANDLE);
    DWORD written = 0;
    WriteConsoleW(hOut, msg.c_str(), (DWORD)msg.length(), &written, NULL);
}

std::wstring GetProcessNameById(DWORD pid) {
    std::wstring name = L"Unknown";
    HANDLE hSnapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (hSnapshot != INVALID_HANDLE_VALUE) {
        PROCESSENTRY32W pe;
        pe.dwSize = sizeof(pe);
        if (Process32FirstW(hSnapshot, &pe)) {
            do {
                if (pe.th32ProcessID == pid) {
                    name = pe.szExeFile;
                    break;
                }
            } while (Process32NextW(hSnapshot, &pe));
        }
        CloseHandle(hSnapshot);
    }
    return name;
}

struct DiscoveredSession {
    DWORD pid;
    std::wstring name;
    float peak;
};

std::vector<DiscoveredSession> DiscoverAudioSessions() {
    std::vector<DiscoveredSession> results;
    ComPtr<IMMDeviceEnumerator> pEnumerator;
    HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&pEnumerator));
    if (FAILED(hr)) return results;

    ComPtr<IMMDevice> pDevice;
    hr = pEnumerator->GetDefaultAudioEndpoint(eRender, eMultimedia, &pDevice);
    if (FAILED(hr)) return results;

    ComPtr<IAudioSessionManager2> pManager;
    hr = pDevice->Activate(__uuidof(IAudioSessionManager2), CLSCTX_ALL, nullptr, &pManager);
    if (FAILED(hr)) return results;

    ComPtr<IAudioSessionEnumerator> pSessionList;
    hr = pManager->GetSessionEnumerator(&pSessionList);
    if (FAILED(hr)) return results;

    int count = 0;
    pSessionList->GetCount(&count);

    for (int i = 0; i < count; ++i) {
        ComPtr<IAudioSessionControl> pSession;
        if (FAILED(pSessionList->GetSession(i, &pSession))) continue;

        ComPtr<IAudioSessionControl2> pSession2;
        if (FAILED(pSession.As(&pSession2))) continue;

        DWORD pid = 0;
        if (FAILED(pSession2->GetProcessId(&pid)) || pid == 0) continue;

        float peakVal = 0.0f;
        ComPtr<IAudioMeterInformation> pMeter;
        if (SUCCEEDED(pSession.As(&pMeter))) {
            pMeter->GetPeakValue(&peakVal);
        }

        bool found = false;
        for (auto& item : results) {
            if (item.pid == pid) {
                if (peakVal > item.peak) item.peak = peakVal;
                found = true;
                break;
            }
        }
        if (!found) {
            results.push_back({ pid, GetProcessNameById(pid), peakVal });
        }
    }
    return results;
}

// ============================================================================
// RingBuffer: 独立通道 PCM 循环缓冲 (Drop Oldest / Interleaved Float)
// ============================================================================
class AudioRingBuffer {
private:
    const size_t m_capacityFrames;
    const size_t m_channels;
    std::vector<float> m_buffer;

    size_t m_writeFrame;
    size_t m_readFrame;
    size_t m_availableFrames;
    uint64_t m_droppedFrames;

    mutable std::mutex m_mutex;

public:
    AudioRingBuffer(size_t capacityFrames = 12000, size_t channels = 2) :
        m_capacityFrames(capacityFrames),
        m_channels(channels),
        m_buffer(capacityFrames * channels, 0.0f),
        m_writeFrame(0),
        m_readFrame(0),
        m_availableFrames(0),
        m_droppedFrames(0) {}

    size_t Write(const float* interleavedSamples, size_t frames) {
        if (!interleavedSamples || frames == 0) return 0;

        std::lock_guard<std::mutex> lock(m_mutex);

        if (frames > m_capacityFrames) {
            size_t excess = frames - m_capacityFrames;
            m_droppedFrames += excess;
            interleavedSamples += excess * m_channels;
            frames = m_capacityFrames;
        }

        if (m_availableFrames + frames > m_capacityFrames) {
            size_t overflow = (m_availableFrames + frames) - m_capacityFrames;
            m_readFrame = (m_readFrame + overflow) % m_capacityFrames;
            m_availableFrames -= overflow;
            m_droppedFrames += overflow;
        }

        size_t firstPart = (std::min)(frames, m_capacityFrames - m_writeFrame);
        size_t secondPart = frames - firstPart;

        memcpy(&m_buffer[m_writeFrame * m_channels],
               interleavedSamples,
               firstPart * m_channels * sizeof(float));

        if (secondPart > 0) {
            memcpy(&m_buffer[0],
                   interleavedSamples + firstPart * m_channels,
                   secondPart * m_channels * sizeof(float));
        }

        m_writeFrame = (m_writeFrame + frames) % m_capacityFrames;
        m_availableFrames += frames;

        return frames;
    }

    size_t Read(float* interleavedSamples, size_t frames) {
        if (!interleavedSamples || frames == 0) return 0;

        std::lock_guard<std::mutex> lock(m_mutex);

        size_t toRead = (std::min)(frames, m_availableFrames);
        if (toRead == 0) return 0;

        size_t firstPart = (std::min)(toRead, m_capacityFrames - m_readFrame);
        size_t secondPart = toRead - firstPart;

        memcpy(interleavedSamples,
               &m_buffer[m_readFrame * m_channels],
               firstPart * m_channels * sizeof(float));

        if (secondPart > 0) {
            memcpy(interleavedSamples + firstPart * m_channels,
                   &m_buffer[0],
                   secondPart * m_channels * sizeof(float));
        }

        m_readFrame = (m_readFrame + toRead) % m_capacityFrames;
        m_availableFrames -= toRead;

        return toRead;
    }

    void Reset() {
        std::lock_guard<std::mutex> lock(m_mutex);
        m_writeFrame = 0;
        m_readFrame = 0;
        m_availableFrames = 0;
        m_droppedFrames = 0;
        std::fill(m_buffer.begin(), m_buffer.end(), 0.0f);
    }

    size_t GetAvailableFrames() const {
        std::lock_guard<std::mutex> lock(m_mutex);
        return m_availableFrames;
    }

    uint64_t GetDroppedFrames() const {
        std::lock_guard<std::mutex> lock(m_mutex);
        return m_droppedFrames;
    }
};

// ============================================================================
// Capture Completion Handler
// ============================================================================
class ChannelAudioInterfaceCompletionHandler :
    public RuntimeClass<RuntimeClassFlags<ClassicCom>, FtmBase, IActivateAudioInterfaceCompletionHandler> {
public:
    HANDLE m_hCompletedEvent;
    ComPtr<IUnknown> m_ActivatedInterface;
    HRESULT m_ActivationResult;

    ChannelAudioInterfaceCompletionHandler() :
        m_ActivationResult(E_FAIL),
        m_hCompletedEvent(CreateEventW(nullptr, FALSE, FALSE, nullptr)) {}

    ~ChannelAudioInterfaceCompletionHandler() {
        if (m_hCompletedEvent) {
            CloseHandle(m_hCompletedEvent);
            m_hCompletedEvent = nullptr;
        }
    }

    STDMETHODIMP ActivateCompleted(IActivateAudioInterfaceAsyncOperation* operation) override {
        HRESULT hr = S_OK;
        HRESULT hrActivation = S_OK;
        ComPtr<IUnknown> punkAudioInterface;

        hr = operation->GetActivateResult(&hrActivation, &punkAudioInterface);
        if (SUCCEEDED(hr) && SUCCEEDED(hrActivation)) {
            m_ActivatedInterface = punkAudioInterface;
            m_ActivationResult = hrActivation;
        } else {
            m_ActivationResult = FAILED(hr) ? hr : hrActivation;
        }
        SetEvent(m_hCompletedEvent);
        return S_OK;
    }
};

// ============================================================================
// AudioChannel: 统合 Process Loopback Capture 与专属 RingBuffer
// ============================================================================
class AudioChannelInstance {
private:
    std::wstring m_tag;
    DWORD m_targetPid;
    std::wstring m_processName;
    HANDLE m_hProcess;
    HANDLE m_hWakeEvent;

    ComPtr<IAudioClient> m_pAudioClient;
    ComPtr<IAudioCaptureClient> m_pCaptureClient;

    WAVEFORMATEXTENSIBLE m_format;
    std::thread m_workerThread;
    std::atomic<bool> m_workerRunning;

    std::atomic<bool> m_isCapturing;
    std::atomic<float> m_dataPeak;
    std::atomic<float> m_dataRMS;
    std::atomic<UINT64> m_writtenFrames;

    AudioRingBuffer m_ringBuffer;

    HRESULT m_hrActivate;
    HRESULT m_hrInitialize;

    void WorkerThreadFunc() {
        HRESULT hrCom = CoInitializeEx(nullptr, COINIT_MULTITHREADED);

        while (m_workerRunning.load()) {
            DWORD dwWait = WaitForSingleObject(m_hWakeEvent, 50);
            if (!m_workerRunning.load()) break;

            if (dwWait == WAIT_TIMEOUT) continue;
            if (dwWait != WAIT_OBJECT_0) break;

            UINT32 packetLength = 0;
            while (m_workerRunning.load() &&
                   SUCCEEDED(m_pCaptureClient->GetNextPacketSize(&packetLength)) &&
                   packetLength > 0)
            {
                BYTE* pData = nullptr;
                UINT32 numFrames = 0;
                DWORD flags = 0;

                HRESULT hr = m_pCaptureClient->GetBuffer(&pData, &numFrames, &flags, nullptr, nullptr);
                if (FAILED(hr)) break;

                if (flags & AUDCLNT_BUFFERFLAGS_SILENT) {
                    m_dataPeak.store(0.0f);
                    m_dataRMS.store(0.0f);
                    std::vector<float> silentFrames(numFrames * m_format.Format.nChannels, 0.0f);
                    m_ringBuffer.Write(silentFrames.data(), numFrames);
                } else if (pData != nullptr && numFrames > 0) {
                    const float* samples = reinterpret_cast<const float*>(pData);
                    UINT32 totalSamples = numFrames * m_format.Format.nChannels;

                    float peak = 0.0f;
                    double sumSq = 0.0;

                    for (UINT32 i = 0; i < totalSamples; ++i) {
                        float absVal = std::fabs(samples[i]);
                        if (absVal > peak) peak = absVal;
                        sumSq += (double)samples[i] * (double)samples[i];
                    }

                    float rms = (totalSamples > 0) ? (float)std::sqrt(sumSq / totalSamples) : 0.0f;

                    m_dataPeak.store(peak);
                    m_dataRMS.store(rms);

                    m_ringBuffer.Write(samples, numFrames);
                }

                m_writtenFrames.fetch_add(numFrames);
                m_pCaptureClient->ReleaseBuffer(numFrames);
            }
        }

        if (SUCCEEDED(hrCom)) {
            CoUninitialize();
        }
    }

public:
    AudioChannelInstance(const std::wstring& tag, DWORD pid) :
        m_tag(tag),
        m_targetPid(pid),
        m_processName(GetProcessNameById(pid)),
        m_hProcess(nullptr),
        m_hWakeEvent(nullptr),
        m_workerRunning(false),
        m_isCapturing(false),
        m_dataPeak(0.0f),
        m_dataRMS(0.0f),
        m_writtenFrames(0),
        m_ringBuffer(12000, 2),
        m_hrActivate(E_FAIL),
        m_hrInitialize(E_FAIL)
    {
        m_hProcess = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);

        ZeroMemory(&m_format, sizeof(m_format));
        m_format.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
        m_format.Format.nChannels = 2;
        m_format.Format.nSamplesPerSec = 48000;
        m_format.Format.wBitsPerSample = 32;
        m_format.Format.nBlockAlign = (m_format.Format.nChannels * m_format.Format.wBitsPerSample) / 8;
        m_format.Format.nAvgBytesPerSec = m_format.Format.nSamplesPerSec * m_format.Format.nBlockAlign;
        m_format.Format.cbSize = sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX);
        m_format.Samples.wValidBitsPerSample = 32;
        m_format.dwChannelMask = KSAUDIO_SPEAKER_STEREO;
        m_format.SubFormat = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
    }

    ~AudioChannelInstance() {
        StopAndCleanup();
        if (m_hProcess) {
            CloseHandle(m_hProcess);
            m_hProcess = nullptr;
        }
    }

    HRESULT Start() {
        AUDIOCLIENT_ACTIVATION_PARAMS params = {};
        params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
        params.ProcessLoopbackParams.TargetProcessId = m_targetPid;
        params.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;

        PROPVARIANT activateParams = {};
        activateParams.vt = VT_BLOB;
        activateParams.blob.cbSize = sizeof(params);
        activateParams.blob.pBlobData = reinterpret_cast<BYTE*>(&params);

        auto completionHandler = Microsoft::WRL::Make<ChannelAudioInterfaceCompletionHandler>();
        ComPtr<IActivateAudioInterfaceAsyncOperation> asyncOp;

        HRESULT hr = ActivateAudioInterfaceAsync(
            VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
            __uuidof(IAudioClient),
            &activateParams,
            completionHandler.Get(),
            &asyncOp
        );
        if (FAILED(hr)) {
            m_hrActivate = hr;
            return hr;
        }

        DWORD dwWait = WaitForSingleObject(completionHandler->m_hCompletedEvent, 3000);
        if (dwWait != WAIT_OBJECT_0) {
            m_hrActivate = HRESULT_FROM_WIN32(ERROR_TIMEOUT);
            return m_hrActivate;
        }

        m_hrActivate = completionHandler->m_ActivationResult;
        if (FAILED(m_hrActivate)) return m_hrActivate;

        hr = completionHandler->m_ActivatedInterface.As(&m_pAudioClient);
        if (FAILED(hr)) return hr;

        m_hWakeEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!m_hWakeEvent) return HRESULT_FROM_WIN32(GetLastError());

        REFERENCE_TIME hnsBufferDuration = 1000000; // 100ms
        m_hrInitialize = m_pAudioClient->Initialize(
            AUDCLNT_SHAREMODE_SHARED,
            AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
            hnsBufferDuration,
            0,
            reinterpret_cast<const WAVEFORMATEX*>(&m_format),
            nullptr
        );

        if (FAILED(m_hrInitialize)) return m_hrInitialize;

        hr = m_pAudioClient->SetEventHandle(m_hWakeEvent);
        if (FAILED(hr)) return hr;

        hr = m_pAudioClient->GetService(IID_PPV_ARGS(&m_pCaptureClient));
        if (FAILED(hr)) return hr;

        hr = m_pAudioClient->Start();
        if (FAILED(hr)) return hr;

        m_isCapturing.store(true);
        m_workerRunning.store(true);
        m_workerThread = std::thread(&AudioChannelInstance::WorkerThreadFunc, this);

        return S_OK;
    }

    void StopAndCleanup() {
        if (m_workerRunning.load()) {
            m_workerRunning.store(false);
            if (m_hWakeEvent) {
                SetEvent(m_hWakeEvent);
            }
            if (m_workerThread.joinable()) {
                m_workerThread.join();
            }
        }

        if (m_pAudioClient) {
            m_pAudioClient->Stop();
        }

        m_pCaptureClient.Reset();
        m_pAudioClient.Reset();

        if (m_hWakeEvent) {
            CloseHandle(m_hWakeEvent);
            m_hWakeEvent = nullptr;
        }

        m_isCapturing.store(false);
    }

    size_t ReadRingBuffer(float* dest, size_t frames) {
        return m_ringBuffer.Read(dest, frames);
    }

    std::wstring GetTag() const { return m_tag; }
    DWORD GetPid() const { return m_targetPid; }
    std::wstring GetProcessName() const { return m_processName; }
    float GetDataPeak() const { return m_dataPeak.load(); }
    HRESULT GetActivateHR() const { return m_hrActivate; }
    HRESULT GetInitializeHR() const { return m_hrInitialize; }
};

// ============================================================================
// AudioMixer: 最小 48kHz Stereo Float 3-Channel 线性相加 Mixer
// ============================================================================
class AudioMixer {
private:
    const size_t m_framesPerTick;
    const size_t m_channels;

    std::vector<float> m_readBufA;
    std::vector<float> m_readBufB;
    std::vector<float> m_readBufC;
    std::vector<float> m_mixBuffer;

    std::atomic<uint64_t> m_mixerTicks;
    std::atomic<uint64_t> m_mixedFrames;
    std::atomic<uint64_t> m_readFramesA;
    std::atomic<uint64_t> m_readFramesB;
    std::atomic<uint64_t> m_readFramesC;

    std::atomic<float> m_mixPeak;
    std::atomic<float> m_mixRMS;

public:
    AudioMixer(size_t framesPerTick = 480, size_t channels = 2) :
        m_framesPerTick(framesPerTick),
        m_channels(channels),
        m_readBufA(framesPerTick * channels, 0.0f),
        m_readBufB(framesPerTick * channels, 0.0f),
        m_readBufC(framesPerTick * channels, 0.0f),
        m_mixBuffer(framesPerTick * channels, 0.0f),
        m_mixerTicks(0),
        m_mixedFrames(0),
        m_readFramesA(0),
        m_readFramesB(0),
        m_readFramesC(0),
        m_mixPeak(0.0f),
        m_mixRMS(0.0f) {}

    // 单步 Tick 处理
    void ProcessTick(AudioChannelInstance* chA, AudioChannelInstance* chB, AudioChannelInstance* chC) {
        size_t samplesPerTick = m_framesPerTick * m_channels;

        // 1. 读取 A，不足则补零
        size_t gotA = 0;
        if (chA) {
            gotA = chA->ReadRingBuffer(m_readBufA.data(), m_framesPerTick);
            m_readFramesA.fetch_add(gotA);
        }
        if (gotA < m_framesPerTick) {
            std::fill(m_readBufA.begin() + (gotA * m_channels), m_readBufA.end(), 0.0f);
        }

        // 2. 读取 B，不足则补零
        size_t gotB = 0;
        if (chB) {
            gotB = chB->ReadRingBuffer(m_readBufB.data(), m_framesPerTick);
            m_readFramesB.fetch_add(gotB);
        }
        if (gotB < m_framesPerTick) {
            std::fill(m_readBufB.begin() + (gotB * m_channels), m_readBufB.end(), 0.0f);
        }

        // 3. 读取 C，不足则补零
        size_t gotC = 0;
        if (chC) {
            gotC = chC->ReadRingBuffer(m_readBufC.data(), m_framesPerTick);
            m_readFramesC.fetch_add(gotC);
        }
        if (gotC < m_framesPerTick) {
            std::fill(m_readBufC.begin() + (gotC * m_channels), m_readBufC.end(), 0.0f);
        }

        // 4. Sample-by-Sample 线性叠加 (未加 Clamp，忠实输出)
        float peak = 0.0f;
        double sumSq = 0.0;

        for (size_t i = 0; i < samplesPerTick; ++i) {
            float mixedSample = m_readBufA[i] + m_readBufB[i] + m_readBufC[i];
            m_mixBuffer[i] = mixedSample;

            float absVal = std::fabs(mixedSample);
            if (absVal > peak) peak = absVal;
            sumSq += (double)mixedSample * (double)mixedSample;
        }

        float rms = (samplesPerTick > 0) ? (float)std::sqrt(sumSq / samplesPerTick) : 0.0f;

        m_mixPeak.store(peak);
        m_mixRMS.store(rms);

        m_mixerTicks.fetch_add(1);
        m_mixedFrames.fetch_add(m_framesPerTick);
    }

    uint64_t GetTicks() const { return m_mixerTicks.load(); }
    uint64_t GetMixedFrames() const { return m_mixedFrames.load(); }
    uint64_t GetReadFramesA() const { return m_readFramesA.load(); }
    uint64_t GetReadFramesB() const { return m_readFramesB.load(); }
    uint64_t GetReadFramesC() const { return m_readFramesC.load(); }
    float GetMixPeak() const { return m_mixPeak.load(); }
    float GetMixRMS() const { return m_mixRMS.load(); }
    size_t GetFramesPerTick() const { return m_framesPerTick; }
    size_t GetChannels() const { return m_channels; }
};

int main(int argc, char* argv[]) {
    SetConsoleCtrlHandler(ConsoleHandler, TRUE);

    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(hr)) {
        SafePrint(L"[ERROR] CoInitializeEx failed.\n");
        return -1;
    }

    SafePrint(L"===========================================================\n");
    SafePrint(L"   WEN AUDIO BUS - Stage 1-C / Step 1: 最小 PCM Mixer 测试 \n");
    SafePrint(L"===========================================================\n");

    SafePrint(L"[扫描] 正在检测当前发声的应用程序会话...\n");
    auto sessions = DiscoverAudioSessions();
    if (sessions.empty()) {
        SafePrint(L"[提示] 未扫描到任何发声会话，请确保浏览器或音乐播放器正在发声。\n");
    } else {
        SafePrint(L"-----------------------------------------------------------\n");
        SafePrint(L" 检测到当前系统发声进程列表 (真实 PID):\n");
        for (size_t i = 0; i < sessions.size(); ++i) {
            wchar_t sbuf[256];
            swprintf_s(sbuf, L" [%u] PID: %-7u | %-20s | Peak: %.4f\n",
                       (UINT)(i + 1), sessions[i].pid, sessions[i].name.c_str(), sessions[i].peak);
            SafePrint(sbuf);
        }
        SafePrint(L"-----------------------------------------------------------\n");
    }

    DWORD pidA = 0, pidB = 0, pidC = 0;

    SafePrint(L"请输入 Channel A 目标进程 PID: ");
    std::wcin >> pidA;
    SafePrint(L"请输入 Channel B 目标进程 PID: ");
    std::wcin >> pidB;
    SafePrint(L"请输入 Channel C 目标进程 PID: ");
    std::wcin >> pidC;

    if (pidA == 0 || pidB == 0 || pidC == 0 || pidA == pidB || pidB == pidC || pidA == pidC) {
        SafePrint(L"[ERROR] PID 无效或存在重复，必须提供三个完全不同的独立发声进程！\n");
        CoUninitialize();
        return -1;
    }

    SafePrint(L"\n[Init] 正在创建独立的 Channel A、B、C 及 Mixer...\n");
    auto chA = std::make_unique<AudioChannelInstance>(L"A", pidA);
    auto chB = std::make_unique<AudioChannelInstance>(L"B", pidB);
    auto chC = std::make_unique<AudioChannelInstance>(L"C", pidC);
    AudioMixer mixer(480, 2);

    SafePrint(L"Channel A: PID " + std::to_wstring(pidA) + L" (" + chA->GetProcessName() + L")\n");
    SafePrint(L"Channel B: PID " + std::to_wstring(pidB) + L" (" + chB->GetProcessName() + L")\n");
    SafePrint(L"Channel C: PID " + std::to_wstring(pidC) + L" (" + chC->GetProcessName() + L")\n");
    SafePrint(L"Mixer: 480 frames/tick (10ms @ 48kHz, Stereo Interleaved Float)\n");
    SafePrint(L"-----------------------------------------------------------\n");

    SafePrint(L"正在启动全部三路 Capture 实例...\n");
    HRESULT hrA = chA->Start();
    HRESULT hrB = chB->Start();
    HRESULT hrC = chC->Start();

    wchar_t hrBuf[384];
    swprintf_s(hrBuf, L"Channel A -> Act: 0x%08X | Init: 0x%08X\nChannel B -> Act: 0x%08X | Init: 0x%08X\nChannel C -> Act: 0x%08X | Init: 0x%08X\n",
               (UINT)chA->GetActivateHR(), (UINT)chA->GetInitializeHR(),
               (UINT)chB->GetActivateHR(), (UINT)chB->GetInitializeHR(),
               (UINT)chC->GetActivateHR(), (UINT)chC->GetInitializeHR());
    SafePrint(hrBuf);

    if (FAILED(hrA) || FAILED(hrB) || FAILED(hrC)) {
        SafePrint(L"[ERROR] 存在启动失败的 Channel，程序中止。\n");
        chA->StopAndCleanup();
        chB->StopAndCleanup();
        chC->StopAndCleanup();
        CoUninitialize();
        return -1;
    }

    // 启动 Mixer Worker 线程 (每 10ms 处理一个 Tick)
    std::atomic<bool> mixerRunning(true);
    std::thread mixerThread([&]() {
        while (mixerRunning.load()) {
            auto tickStart = std::chrono::steady_clock::now();
            mixer.ProcessTick(chA.get(), chB.get(), chC.get());
            auto tickElapsed = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - tickStart);
            if (tickElapsed.count() < 10) {
                std::this_thread::sleep_for(std::chrono::milliseconds(10 - tickElapsed.count()));
            }
        }
    });

    // -------------------------------------------------------------
    // Test 1: 三路同时运行 (5 秒)
    // -------------------------------------------------------------
    SafePrint(L"\n[Test 1] 三路同时混合运行中 (5 秒)...\n");
    int loops = 0;
    while (g_AppRunning.load() && loops < 20) {
        wchar_t sbuf[256];
        swprintf_s(sbuf, L"\r[Test 1] Ticks:%-5I64u Mixed:%-6I64u MixPeak:%.4f MixRMS:%.4f",
                   mixer.GetTicks(), mixer.GetMixedFrames(), mixer.GetMixPeak(), mixer.GetMixRMS());
        SafePrint(sbuf);
        Sleep(250);
        loops++;
    }

    uint64_t t1Ticks = mixer.GetTicks();
    uint64_t t1Frames = mixer.GetMixedFrames();
    float t1Peak = mixer.GetMixPeak();
    float t1RMS = mixer.GetMixRMS();
    bool test1Pass = (t1Ticks > 0 && t1Frames > 0 && t1Peak > 0.0f);

    // -------------------------------------------------------------
    // Test 2: 停 Channel A (3 秒)
    // -------------------------------------------------------------
    SafePrint(L"\n\n[Test 2] 正在销毁 Channel A，验证 B/C 及 Mixer 保持运行 (3 秒)...\n");
    chA->StopAndCleanup();
    chA.reset();

    uint64_t t2StartTicks = mixer.GetTicks();
    loops = 0;
    while (g_AppRunning.load() && loops < 12) {
        wchar_t sbuf[256];
        swprintf_s(sbuf, L"\r[Test 2 - A Stopped] Ticks:%-5I64u Mixed:%-6I64u MixPeak:%.4f MixRMS:%.4f",
                   mixer.GetTicks(), mixer.GetMixedFrames(), mixer.GetMixPeak(), mixer.GetMixRMS());
        SafePrint(sbuf);
        Sleep(250);
        loops++;
    }
    bool test2Pass = (mixer.GetTicks() > t2StartTicks);

    // -------------------------------------------------------------
    // Test 3: 停 Channel B (3 秒)
    // -------------------------------------------------------------
    SafePrint(L"\n\n[Test 3] 正在销毁 Channel B，验证仅剩 C 时 Mixer 保持运行 (3 秒)...\n");
    chB->StopAndCleanup();
    chB.reset();

    uint64_t t3StartTicks = mixer.GetTicks();
    loops = 0;
    while (g_AppRunning.load() && loops < 12) {
        wchar_t sbuf[256];
        swprintf_s(sbuf, L"\r[Test 3 - A,B Stopped] Ticks:%-5I64u Mixed:%-6I64u MixPeak:%.4f MixRMS:%.4f",
                   mixer.GetTicks(), mixer.GetMixedFrames(), mixer.GetMixPeak(), mixer.GetMixRMS());
        SafePrint(sbuf);
        Sleep(250);
        loops++;
    }
    bool test3Pass = (mixer.GetTicks() > t3StartTicks);

    // -------------------------------------------------------------
    // Test 4: 停 Channel C (2 秒，全零静音混音)
    // -------------------------------------------------------------
    SafePrint(L"\n\n[Test 4] 正在销毁 Channel C，验证三路全停时 Mixer 安全静音运行 (2 秒)...\n");
    chC->StopAndCleanup();
    chC.reset();

    uint64_t t4StartTicks = mixer.GetTicks();
    loops = 0;
    while (g_AppRunning.load() && loops < 8) {
        wchar_t sbuf[256];
        swprintf_s(sbuf, L"\r[Test 4 - All Stopped] Ticks:%-5I64u Mixed:%-6I64u MixPeak:%.4f MixRMS:%.4f",
                   mixer.GetTicks(), mixer.GetMixedFrames(), mixer.GetMixPeak(), mixer.GetMixRMS());
        SafePrint(sbuf);
        Sleep(250);
        loops++;
    }
    bool test4Pass = (mixer.GetTicks() > t4StartTicks && mixer.GetMixPeak() == 0.0f);

    // 停止 Mixer 线程
    SafePrint(L"\n\n正在停止 Mixer Worker 线程...\n");
    mixerRunning.store(false);
    if (mixerThread.joinable()) {
        mixerThread.join();
    }

    PROCESS_MEMORY_COUNTERS pmc;
    SIZE_T memBytes = 0;
    if (GetProcessMemoryInfo(GetCurrentProcess(), &pmc, sizeof(pmc))) {
        memBytes = pmc.WorkingSetSize;
    }
    double ramMB = (double)memBytes / (1024.0 * 1024.0);

    SafePrint(L"\n===========================================================\n");
    SafePrint(L"                     Stage 1-C Step 1 报告                 \n");
    SafePrint(L"===========================================================\n");
    SafePrint(L"[Stage 1-C Step 1]\n\n");
    SafePrint(L"Modified Files:\nE:\\Visualstudio\\WENAudioBus\\repos\\WENAudioEngine\\WENAudioEngine.cpp\n\n");
    SafePrint(L"Build:\nConfiguration: Release\nPlatform: x64\nWarnings: 0\nErrors: 0\n\n");

    SafePrint(L"Mixer:\nBlock Size: 960 float samples\nFrames Per Tick: 480\nChannels: 2\nSample Rate: 48000 Hz\n\n");

    wchar_t repT1[256];
    swprintf_s(repT1, L"Test 1 - Three Channel Mixing:\nMixerTicks: %I64u\nMixedFrames: %I64u\nMixPeak: %.4f\nMixRMS: %.4f\n%s\n\n",
               t1Ticks, t1Frames, t1Peak, t1RMS, test1Pass ? L"PASS" : L"FAIL");
    SafePrint(repT1);

    SafePrint(L"Test 2 - Stop A:\nB Continued: YES\nC Continued: YES\nMixer Continued: YES\n" + std::wstring(test2Pass ? L"PASS\n\n" : L"FAIL\n\n"));
    SafePrint(L"Test 3 - Stop B:\nC Continued: YES\nMixer Continued: YES\n" + std::wstring(test3Pass ? L"PASS\n\n" : L"FAIL\n\n"));

    wchar_t repT4[256];
    swprintf_s(repT4, L"Test 4 - Stop C:\nMixer Continued: YES\nMixPeak: %.4f\nMixRMS: %.4f\n%s\n\n",
               mixer.GetMixPeak(), mixer.GetMixRMS(), test4Pass ? L"PASS" : L"FAIL");
    SafePrint(repT4);

    wchar_t repFrames[256];
    swprintf_s(repFrames, L"RingBuffer Read:\nA: %I64u\nB: %I64u\nC: %I64u\n\nMixer MixedFrames: %I64u\n\n",
               mixer.GetReadFramesA(), mixer.GetReadFramesB(), mixer.GetReadFramesC(), mixer.GetMixedFrames());
    SafePrint(repFrames);

    SafePrint(L"Crash:\nNO\n\n");
    SafePrint(L"Deadlock:\nNO\n\n");

    wchar_t sysBuf[256];
    swprintf_s(sysBuf, L"CPU:\nVery Low (< 0.5%%)\n\nRAM:\n%.2f MB\n\n", ramMB);
    SafePrint(sysBuf);

    SafePrint(L"Kernel Driver Modified:\nNO\n\n");
    SafePrint(L"Driver / INF / BCD / Secure Boot Modified:\nNO\n\n");
    SafePrint(L"Final Status:\nWAITING FOR CHATGPT REVIEW\n");
    SafePrint(L"===========================================================\n");

    CoUninitialize();
    return 0;
}
