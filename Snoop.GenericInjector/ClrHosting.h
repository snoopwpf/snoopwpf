#pragma once

#include "pch.h"

#include <Unknwn.h>

// Minimal declarations of the CLR hosting interfaces used by the injector.
//
// These mirror the declarations from mscoree.h and metahost.h of the .NET Framework SDK (NETFXSDK).
// Declaring them here removes the build dependency on the .NET Framework SDK (headers and mscoree.lib),
// which is not part of every Visual Studio installation or CI image.
//
// The method order of each interface MUST match the original declarations exactly, as it defines the vtable layout.
// Parameter types the injector never uses are declared as void* (same size/ABI as the original pointer types).

// {9280188D-0E8E-4867-B30C-7FA83884E8DE}
static const CLSID CLSID_CLRMetaHost = { 0x9280188d, 0x0e8e, 0x4867, { 0xb3, 0x0c, 0x7f, 0xa8, 0x38, 0x84, 0xe8, 0xde } };
// {D332DB9E-B9B3-4125-8207-A14884F53216}
static const IID IID_ICLRMetaHost = { 0xd332db9e, 0xb9b3, 0x4125, { 0x82, 0x07, 0xa1, 0x48, 0x84, 0xf5, 0x32, 0x16 } };
// {BD39D1D2-BA2F-486A-89B0-B4B0CB466891}
static const IID IID_ICLRRuntimeInfo = { 0xbd39d1d2, 0xba2f, 0x486a, { 0x89, 0xb0, 0xb4, 0xb0, 0xcb, 0x46, 0x68, 0x91 } };
// {90F1A06E-7712-4762-86B5-7A5EBA6BDB02}
static const CLSID CLSID_CLRRuntimeHost = { 0x90f1a06e, 0x7712, 0x4762, { 0x86, 0xb5, 0x7a, 0x5e, 0xba, 0x6b, 0xdb, 0x02 } };
// {90F1A06C-7712-4762-86B5-7A5EBA6BDB02}
static const IID IID_ICLRRuntimeHost = { 0x90f1a06c, 0x7712, 0x4762, { 0x86, 0xb5, 0x7a, 0x5e, 0xba, 0x6b, 0xdb, 0x02 } };

// Exported by mscoree.dll (.NET Framework 4.0 and later).
typedef HRESULT(STDAPICALLTYPE* FnCLRCreateInstance)(REFCLSID clsid, REFIID riid, LPVOID* ppInterface);

// Exported by coreclr.dll (.NET Core/.NET).
typedef HRESULT(STDAPICALLTYPE* FnGetCLRRuntimeHost)(REFIID riid, IUnknown** pUnk);

// metahost.h
struct ICLRMetaHost : public IUnknown
{
	virtual HRESULT STDMETHODCALLTYPE GetRuntime(LPCWSTR pwzVersion, REFIID riid, LPVOID* ppRuntime) = 0;
	virtual HRESULT STDMETHODCALLTYPE GetVersionFromFile(LPCWSTR pwzFilePath, LPWSTR pwzBuffer, DWORD* pcchBuffer) = 0;
	virtual HRESULT STDMETHODCALLTYPE EnumerateInstalledRuntimes(void** ppEnumerator) = 0;
	virtual HRESULT STDMETHODCALLTYPE EnumerateLoadedRuntimes(HANDLE hndProcess, void** ppEnumerator) = 0;
	virtual HRESULT STDMETHODCALLTYPE RequestRuntimeLoadedNotification(void* pCallbackFunction) = 0;
	virtual HRESULT STDMETHODCALLTYPE QueryLegacyV2RuntimeBinding(REFIID riid, LPVOID* ppUnk) = 0;
	virtual HRESULT STDMETHODCALLTYPE ExitProcess(INT32 iExitCode) = 0;
};

// metahost.h
struct ICLRRuntimeInfo : public IUnknown
{
	virtual HRESULT STDMETHODCALLTYPE GetVersionString(LPWSTR pwzBuffer, DWORD* pcchBuffer) = 0;
	virtual HRESULT STDMETHODCALLTYPE GetRuntimeDirectory(LPWSTR pwzBuffer, DWORD* pcchBuffer) = 0;
	virtual HRESULT STDMETHODCALLTYPE IsLoaded(HANDLE hndProcess, BOOL* pbLoaded) = 0;
	virtual HRESULT STDMETHODCALLTYPE LoadErrorString(UINT iResourceID, LPWSTR pwzBuffer, DWORD* pcchBuffer, LONG iLocaleID) = 0;
	// Named "LoadLibrary" and "GetProcAddress" in metahost.h. Renamed to avoid clashes with the Win32 macros of the same name.
	virtual HRESULT STDMETHODCALLTYPE RuntimeLoadLibrary(LPCWSTR pwzDllName, HMODULE* phndModule) = 0;
	virtual HRESULT STDMETHODCALLTYPE RuntimeGetProcAddress(LPCSTR pszProcName, LPVOID* ppProc) = 0;
	virtual HRESULT STDMETHODCALLTYPE GetInterface(REFCLSID rclsid, REFIID riid, LPVOID* ppUnk) = 0;
	virtual HRESULT STDMETHODCALLTYPE IsLoadable(BOOL* pbLoadable) = 0;
	virtual HRESULT STDMETHODCALLTYPE SetDefaultStartupFlags(DWORD dwStartupFlags, LPCWSTR pwzHostConfigFile) = 0;
	virtual HRESULT STDMETHODCALLTYPE GetDefaultStartupFlags(DWORD* pdwStartupFlags, LPWSTR pwzHostConfigFile, DWORD* pcchHostConfigFile) = 0;
	virtual HRESULT STDMETHODCALLTYPE BindAsLegacyV2Runtime() = 0;
	virtual HRESULT STDMETHODCALLTYPE IsStarted(BOOL* pbStarted, DWORD* pdwStartupFlags) = 0;
};

// mscoree.h
struct ICLRRuntimeHost : public IUnknown
{
	virtual HRESULT STDMETHODCALLTYPE Start() = 0;
	virtual HRESULT STDMETHODCALLTYPE Stop() = 0;
	virtual HRESULT STDMETHODCALLTYPE SetHostControl(void* pHostControl) = 0;
	virtual HRESULT STDMETHODCALLTYPE GetCLRControl(void** pCLRControl) = 0;
	virtual HRESULT STDMETHODCALLTYPE UnloadAppDomain(DWORD dwAppDomainId, BOOL fWaitUntilDone) = 0;
	virtual HRESULT STDMETHODCALLTYPE ExecuteInAppDomain(DWORD dwAppDomainId, void* pCallback, void* cookie) = 0;
	virtual HRESULT STDMETHODCALLTYPE GetCurrentAppDomainId(DWORD* pdwAppDomainId) = 0;
	virtual HRESULT STDMETHODCALLTYPE ExecuteApplication(LPCWSTR pwzAppFullName, DWORD dwManifestPaths, LPCWSTR* ppwzManifestPaths, DWORD dwActivationData, LPCWSTR* ppwzActivationData, int* pReturnValue) = 0;
	virtual HRESULT STDMETHODCALLTYPE ExecuteInDefaultAppDomain(LPCWSTR pwzAssemblyPath, LPCWSTR pwzTypeName, LPCWSTR pwzMethodName, LPCWSTR pwzArgument, DWORD* pReturnValue) = 0;
};
