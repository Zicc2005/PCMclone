#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdint.h>
#include <stdarg.h>
#include <string.h>
#include <vector>
#include <deque>
#include <string>

// SAE J2534-1 Constants
#define STATUS_NOERROR          0x00
#define ERR_BUFFER_EMPTY        0x10

#define CAN_PROTO               5
#define ISO15765_PROTO          6

#define GET_CONFIG              0x01
#define SET_CONFIG              0x02
#define READ_VBATT              0x03

#pragma pack(push, 1)
typedef struct _PASSTHRU_MSG {
    uint32_t ProtocolID;
    uint32_t RxStatus;
    uint32_t TxFlags;
    uint32_t Timestamp;
    uint32_t DataSize;
    uint32_t ExtraDataIndex;
    uint8_t  Data[4128];
} PASSTHRU_MSG;

typedef struct _SCONFIG {
    uint32_t Parameter;
    uint32_t Value;
} SCONFIG;

typedef struct _SCONFIG_LIST {
    uint32_t NumOfParams;
    SCONFIG* ConfigPtr;
} SCONFIG_LIST;
#pragma pack(pop)

static CRITICAL_SECTION g_cs;
static FILE* g_logFile = NULL;
static FILE* g_flashBin = NULL;
static char g_lastErr[256] = "No error";
static uint32_t g_nextDevId = 1;
static uint32_t g_nextChanId = 100;
static uint32_t g_nextFilterId = 1;
static uint32_t g_activeProto = ISO15765_PROTO;
static uint32_t g_activeFlags = 0;
static uint32_t g_lastTxId = 0x7E0;
static uint32_t g_lastRxId = 0x7E8;
static std::deque<PASSTHRU_MSG> g_rxQueue;

// Log deduplication state
static std::string g_lastTxKey;
static uint32_t g_repeatCount = 0;

static void EnsureLogOpen() {
    if (g_logFile) return;
    CreateDirectoryA("C:\\ClonePCM_J2534_Log", NULL);
    SYSTEMTIME st;
    GetLocalTime(&st);
    char path[260];
    sprintf_s(path, "C:\\ClonePCM_J2534_Log\\j2534_%04d%02d%02d_%02d%02d%02d.log",
              st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond);
    fopen_s(&g_logFile, path, "a");
    if (g_logFile) {
        fprintf(g_logFile, "=== ClonePCM J2534 Spy v1.0.6 (Dedup + RawCAN ISO-TP) ===\n");
        fflush(g_logFile);
    }
}

static void FlushRepeatSummary() {
    if (g_repeatCount > 0 && g_logFile) {
        fprintf(g_logFile, "  ... (goi tin tren lap lai them %u lan)\n", g_repeatCount);
        fflush(g_logFile);
        g_repeatCount = 0;
    }
}

static void Log(const char* fmt, ...) {
    EnsureLogOpen();
    if (!g_logFile) return;
    FlushRepeatSummary();
    SYSTEMTIME st;
    GetLocalTime(&st);
    fprintf(g_logFile, "[%02d:%02d:%02d.%03d] ", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
    va_list args;
    va_start(args, fmt);
    vfprintf(g_logFile, fmt, args);
    va_end(args);
    fprintf(g_logFile, "\n");
    fflush(g_logFile);
}

static std::string FormatHex(const uint8_t* data, uint32_t len) {
    std::string out;
    char buf[8];
    uint32_t maxPrint = len > 64 ? 64 : len;
    for (uint32_t i = 0; i < maxPrint; i++) {
        sprintf_s(buf, "%02X ", data[i]);
        out += buf;
    }
    if (len > 64) {
        sprintf_s(buf, "+%uB", len - 64);
        out += "... [";
        out += buf;
        out += "]";
    }
    return out;
}

static void LogTxDedup(const char* prefix, const uint8_t* data, uint32_t len) {
    EnsureLogOpen();
    if (!g_logFile) return;
    std::string hex = FormatHex(data, len);
    std::string key = std::string(prefix) + "|" + hex;
    if (key == g_lastTxKey) {
        g_repeatCount++;
        return;
    }
    FlushRepeatSummary();
    g_lastTxKey = key;
    SYSTEMTIME st;
    GetLocalTime(&st);
    fprintf(g_logFile, "[%02d:%02d:%02d.%03d] %s (%u bytes): %s\n",
            st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, prefix, len, hex.c_str());
    fflush(g_logFile);
}

static void LogHex(const char* prefix, const uint8_t* data, uint32_t len) {
    EnsureLogOpen();
    if (!g_logFile) return;
    FlushRepeatSummary();
    SYSTEMTIME st;
    GetLocalTime(&st);
    std::string hex = FormatHex(data, len);
    fprintf(g_logFile, "[%02d:%02d:%02d.%03d] %s (%u bytes): %s\n",
            st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, prefix, len, hex.c_str());
    fflush(g_logFile);
}

static uint32_t ReadBE32(const uint8_t* p) {
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | (uint32_t)p[3];
}

static void WriteBE32(uint8_t* p, uint32_t v) {
    p[0] = (uint8_t)((v >> 24) & 0xFF);
    p[1] = (uint8_t)((v >> 16) & 0xFF);
    p[2] = (uint8_t)((v >> 8) & 0xFF);
    p[3] = (uint8_t)(v & 0xFF);
}

static void QueueSimulatedResponse(uint32_t proto, uint32_t txFlags, uint32_t rxCanId, const uint8_t* body, uint32_t bodyLen, bool wrapRawIsoTp) {
    PASSTHRU_MSG rx = {};
    rx.ProtocolID = proto;
    rx.TxFlags = txFlags;
    rx.Timestamp = GetTickCount() * 1000;
    WriteBE32(rx.Data, rxCanId);

    if (wrapRawIsoTp && bodyLen <= 7) {
        uint8_t frame[8] = { 0 };
        frame[0] = (uint8_t)bodyLen;
        memcpy(frame + 1, body, bodyLen);
        memcpy(rx.Data + 4, frame, 8);
        rx.DataSize = 12;
    } else {
        uint32_t copyLen = bodyLen > 4124 ? 4124 : bodyLen;
        if (copyLen > 0) memcpy(rx.Data + 4, body, copyLen);
        rx.DataSize = 4 + copyLen;
    }

    rx.ExtraDataIndex = rx.DataSize;
    g_rxQueue.push_back(rx);
    if (g_repeatCount == 0) {
        LogHex("  -> SIM RX", rx.Data, rx.DataSize);
    }
}

static uint32_t ResolveResponseCanId(uint32_t canId) {
    if (canId == 0x3FE) return 0x3FD;
    if (canId == 0x3FA) return 0x3F9;
    if (canId == 0x612) return 0x611;
    if (canId == 0x1FEA10F1) return 0x1FEAF110;
    if ((canId & 0xFFFF0000) == 0x18DA0000) {
        uint8_t ta = (canId >> 8) & 0xFF;
        uint8_t sa = canId & 0xFF;
        return 0x18DA0000 | ((uint32_t)sa << 8) | ta;
    }
    if (canId >= 0x700 && canId <= 0x7DF) return canId + 8;
    return g_lastRxId;
}

static void HandleVirtualEcuTx(const PASSTHRU_MSG* tx) {
    if (tx->DataSize < 5) return;
    uint32_t canId = ReadBE32(tx->Data);
    const uint8_t* rawBody = tx->Data + 4;
    uint32_t rawLen = tx->DataSize - 4;
    g_lastTxId = canId;
    uint32_t respId = ResolveResponseCanId(canId);

    // Unwrap ISO-TP single frame when sent over Raw CAN (Protocol=5)
    bool isRawIsoTp = false;
    const uint8_t* body = rawBody;
    uint32_t bodyLen = rawLen;
    if (tx->ProtocolID == CAN_PROTO && rawLen == 8 && rawBody[0] >= 1 && rawBody[0] <= 7) {
        isRawIsoTp = true;
        body = rawBody + 1;
        bodyLen = rawBody[0];
    }

    uint8_t sid = body[0];
    if (sid == 0x10) {
        uint8_t sub = bodyLen > 1 ? body[1] : 0x01;
        uint8_t r[] = { 0x50, sub, 0x00, 0x32, 0x01, 0xF4 };
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
    } else if (sid == 0x3E) {
        uint8_t r[] = { 0x7E, 0x00 };
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
    } else if (sid == 0x22 && bodyLen >= 3) {
        uint8_t r[20] = { 0x62, body[1], body[2] };
        const char* txt = "CLONEPCM";
        memcpy(r + 3, txt, 8);
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, isRawIsoTp ? 7 : 11, isRawIsoTp);
    } else if (sid == 0x27 && bodyLen >= 2) {
        uint8_t sub = body[1];
        if (sub & 1) {
            uint8_t r[] = { 0x67, sub, 0x11, 0x22, 0x33, 0x44 };
            QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
        } else {
            uint8_t r[] = { 0x67, sub };
            QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
        }
    } else if (sid == 0x19) {
        uint8_t r[] = { 0x59, 0x02, 0xFF };
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
    } else if (sid == 0x14) {
        uint8_t r[] = { 0x54 };
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
    } else if (sid == 0x31) {
        uint8_t sub = bodyLen > 1 ? body[1] : 0x01;
        uint8_t r1 = bodyLen > 2 ? body[2] : 0xFF;
        uint8_t r2 = bodyLen > 3 ? body[3] : 0x00;
        uint8_t r[] = { 0x71, sub, r1, r2, 0x00 };
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
    } else if (sid == 0x34) {
        if (!g_flashBin) {
            CreateDirectoryA("C:\\ClonePCM_J2534_Log", NULL);
            fopen_s(&g_flashBin, "C:\\ClonePCM_J2534_Log\\captured_flash.bin", "wb");
        }
        uint8_t r[] = { 0x74, 0x20, 0x04, 0x00 };
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
    } else if (sid == 0x36 && bodyLen >= 2) {
        if (g_flashBin && bodyLen > 2) {
            fwrite(body + 2, 1, bodyLen - 2, g_flashBin);
            fflush(g_flashBin);
        }
        uint8_t r[] = { 0x76, body[1] };
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
    } else if (sid == 0x37) {
        if (g_flashBin) { fclose(g_flashBin); g_flashBin = NULL; }
        uint8_t r[] = { 0x77 };
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
    } else if (sid == 0x11) {
        uint8_t r[] = { 0x51, bodyLen > 1 ? body[1] : (uint8_t)0x01 };
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r, sizeof(r), isRawIsoTp);
    } else if (sid == 0x23 && bodyLen >= 7) {
        uint32_t reqLen = body[bodyLen - 1];
        if (reqLen == 0 || reqLen > 256) reqLen = 64;
        std::vector<uint8_t> r(1 + reqLen, 0xAA);
        r[0] = 0x63;
        QueueSimulatedResponse(tx->ProtocolID, tx->TxFlags, respId, r.data(), (uint32_t)r.size(), false);
    }
}

extern "C" {

long __stdcall PassThruOpen(void* pName, uint32_t* pDeviceID) {
    EnterCriticalSection(&g_cs);
    if (pDeviceID) *pDeviceID = g_nextDevId++;
    Log("PassThruOpen(pName=%s) -> DeviceID=%u", pName ? (const char*)pName : "NULL", pDeviceID ? *pDeviceID : 0);
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruClose(uint32_t DeviceID) {
    EnterCriticalSection(&g_cs);
    Log("PassThruClose(DeviceID=%u)", DeviceID);
    if (g_flashBin) { fclose(g_flashBin); g_flashBin = NULL; }
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruConnect(uint32_t DeviceID, uint32_t ProtocolID, uint32_t Flags, uint32_t BaudRate, uint32_t* pChannelID) {
    EnterCriticalSection(&g_cs);
    g_activeProto = ProtocolID;
    g_activeFlags = Flags;
    if (pChannelID) *pChannelID = g_nextChanId++;
    Log("PassThruConnect(Dev=%u, Protocol=%u, Flags=0x%X, Baud=%u) -> ChannelID=%u",
        DeviceID, ProtocolID, Flags, BaudRate, pChannelID ? *pChannelID : 0);
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruDisconnect(uint32_t ChannelID) {
    EnterCriticalSection(&g_cs);
    Log("PassThruDisconnect(ChannelID=%u)", ChannelID);
    g_rxQueue.clear();
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruReadMsgs(uint32_t ChannelID, PASSTHRU_MSG* pMsg, uint32_t* pNumMsgs, uint32_t Timeout) {
    EnterCriticalSection(&g_cs);
    uint32_t requested = pNumMsgs ? *pNumMsgs : 0;
    uint32_t count = 0;
    while (count < requested && !g_rxQueue.empty()) {
        pMsg[count++] = g_rxQueue.front();
        g_rxQueue.pop_front();
    }
    if (pNumMsgs) *pNumMsgs = count;
    LeaveCriticalSection(&g_cs);
    return count > 0 ? STATUS_NOERROR : ERR_BUFFER_EMPTY;
}

long __stdcall PassThruWriteMsgs(uint32_t ChannelID, PASSTHRU_MSG* pMsg, uint32_t* pNumMsgs, uint32_t Timeout) {
    EnterCriticalSection(&g_cs);
    uint32_t n = pNumMsgs ? *pNumMsgs : 0;
    for (uint32_t i = 0; i < n; i++) {
        uint32_t canId = pMsg[i].DataSize >= 4 ? ReadBE32(pMsg[i].Data) : 0;
        char label[64];
        sprintf_s(label, "TX Ch=%u Proto=%u ID=0x%X", ChannelID, pMsg[i].ProtocolID, canId);
        LogTxDedup(label, pMsg[i].Data, pMsg[i].DataSize);
        HandleVirtualEcuTx(&pMsg[i]);
    }
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruStartMsgFilter(uint32_t ChannelID, uint32_t FilterType, PASSTHRU_MSG* pMaskMsg, PASSTHRU_MSG* pPatternMsg, PASSTHRU_MSG* pFlowControlMsg, uint32_t* pFilterID) {
    EnterCriticalSection(&g_cs);
    if (pFilterID) *pFilterID = g_nextFilterId++;
    uint32_t mask = (pMaskMsg && pMaskMsg->DataSize >= 4) ? ReadBE32(pMaskMsg->Data) : 0;
    uint32_t pat = (pPatternMsg && pPatternMsg->DataSize >= 4) ? ReadBE32(pPatternMsg->Data) : 0;
    uint32_t flow = (pFlowControlMsg && pFlowControlMsg->DataSize >= 4) ? ReadBE32(pFlowControlMsg->Data) : 0;
    if (pat != 0) g_lastRxId = pat;
    if (flow != 0) g_lastTxId = flow;
    Log("PassThruStartMsgFilter(Ch=%u, Type=%u, Mask=0x%X, Pattern=0x%X, FlowCtrl=0x%X) -> FilterID=%u",
        ChannelID, FilterType, mask, pat, flow, pFilterID ? *pFilterID : 0);
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruStopMsgFilter(uint32_t ChannelID, uint32_t FilterID) {
    EnterCriticalSection(&g_cs);
    Log("PassThruStopMsgFilter(Ch=%u, FilterID=%u)", ChannelID, FilterID);
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruStartPeriodicMsg(uint32_t ChannelID, PASSTHRU_MSG* pMsg, uint32_t* pMsgID, uint32_t TimeInterval) {
    EnterCriticalSection(&g_cs);
    if (pMsgID) *pMsgID = 1;
    Log("PassThruStartPeriodicMsg(Ch=%u, Interval=%ums)", ChannelID, TimeInterval);
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruStopPeriodicMsg(uint32_t ChannelID, uint32_t MsgID) {
    EnterCriticalSection(&g_cs);
    Log("PassThruStopPeriodicMsg(Ch=%u, MsgID=%u)", ChannelID, MsgID);
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruIoctl(uint32_t HandleID, uint32_t IoctlID, void* pInput, void* pOutput) {
    EnterCriticalSection(&g_cs);
    if (IoctlID == READ_VBATT && pOutput) {
        *(uint32_t*)pOutput = 13800;
        Log("PassThruIoctl(Handle=%u, READ_VBATT) -> 13800 mV", HandleID);
    } else if (IoctlID == SET_CONFIG && pInput) {
        SCONFIG_LIST* list = (SCONFIG_LIST*)pInput;
        for (uint32_t i = 0; i < list->NumOfParams; i++) {
            Log("PassThruIoctl(Handle=%u, SET_CONFIG Param=0x%X, Val=0x%X)",
                HandleID, list->ConfigPtr[i].Parameter, list->ConfigPtr[i].Value);
        }
    } else {
        Log("PassThruIoctl(Handle=%u, IoctlID=0x%X)", HandleID, IoctlID);
    }
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruReadVersion(uint32_t DeviceID, char* pFirmwareVersion, char* pDllVersion, char* pApiVersion) {
    if (pFirmwareVersion) strcpy_s(pFirmwareVersion, 80, "SM2-SPY-FW 2.21.22");
    if (pDllVersion)      strcpy_s(pDllVersion, 80, "ClonePCM_J2534Spy 1.0.6");
    if (pApiVersion)      strcpy_s(pApiVersion, 80, "04.04");
    EnterCriticalSection(&g_cs);
    Log("PassThruReadVersion(Dev=%u)", DeviceID);
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall PassThruGetLastError(char* pErrorDescription) {
    if (pErrorDescription) strcpy_s(pErrorDescription, 80, g_lastErr);
    return STATUS_NOERROR;
}

long __stdcall PassThruSetProgrammingVoltage(uint32_t DeviceID, uint32_t PinNumber, uint32_t Voltage) {
    EnterCriticalSection(&g_cs);
    Log("PassThruSetProgrammingVoltage(Dev=%u, Pin=%u, Voltage=%u mV)", DeviceID, PinNumber, Voltage);
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

long __stdcall ExecPrivateCmd(uint32_t DeviceID, uint32_t CmdID, void* pIn, uint32_t InLen, void* pOut, uint32_t* pOutLen) {
    EnterCriticalSection(&g_cs);
    Log("ExecPrivateCmd(Dev=%u, CmdID=0x%X, InLen=%u)", DeviceID, CmdID, InLen);
    if (pIn && InLen > 0) LogHex("  PrivateCmd Payload", (const uint8_t*)pIn, InLen);
    if (pOutLen) *pOutLen = 0;
    LeaveCriticalSection(&g_cs);
    return STATUS_NOERROR;
}

} // extern "C"

BOOL WINAPI DllMain(HINSTANCE hinstDLL, DWORD fdwReason, LPVOID lpvReserved) {
    if (fdwReason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hinstDLL);
        InitializeCriticalSection(&g_cs);
    } else if (fdwReason == DLL_PROCESS_DETACH) {
        FlushRepeatSummary();
        if (g_flashBin) { fclose(g_flashBin); g_flashBin = NULL; }
        if (g_logFile) { fclose(g_logFile); g_logFile = NULL; }
        DeleteCriticalSection(&g_cs);
    }
    return TRUE;
}
