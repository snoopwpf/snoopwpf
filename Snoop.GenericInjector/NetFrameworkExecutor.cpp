#include "pch.h"
#include "NetFrameworkExecutor.h"

// Returns the ICLRRuntimeHost instance or nullptr on failure.
ICLRRuntimeHost* NetFrameworkExecutor::GetNETFullCLRRuntimeHost()
{
	// mscoree.dll is resolved at runtime instead of linking against mscoree.lib.
	// This removes the build dependency on the .NET Framework SDK and avoids loading mscoree.dll into .NET (Core) processes.
	// The module is intentionally never freed, as the runtime objects we get from it are bound to it.
	this->Log(L"Getting handle for mscoree.dll...");
	auto* const mscoreeModule = ::LoadLibraryW(L"mscoree.dll");

	if (!mscoreeModule)
	{
		this->Log(L"Could not get handle for mscoree.dll.");
		return nullptr;
	}

	this->Log(L"Got handle for mscoree.dll.");

	this->Log(L"Getting handle for CLRCreateInstance...");
	const auto pfnCLRCreateInstance = reinterpret_cast<FnCLRCreateInstance>(::GetProcAddress(mscoreeModule, "CLRCreateInstance"));

	if (!pfnCLRCreateInstance)
	{
		this->Log(L"Could not get handle for CLRCreateInstance.");
		return nullptr;
	}

	this->Log(L"Got handle for CLRCreateInstance.");

	ICLRMetaHost* metaHost = nullptr;
	ICLRRuntimeInfo* runtimeInfo = nullptr;
	ICLRRuntimeHost* runtimeHost = nullptr;

	this->Log(L"Trying to get runtime meta host...");

	if (pfnCLRCreateInstance(CLSID_CLRMetaHost, IID_ICLRMetaHost, reinterpret_cast<LPVOID*>(&metaHost)) == S_OK)
	{
		this->Log(L"Got runtime meta host.");

		this->Log(L"Trying to get runtime info...");

		if (metaHost->GetRuntime(L"v4.0.30319", IID_ICLRRuntimeInfo, reinterpret_cast<LPVOID*>(&runtimeInfo)) == S_OK)
		{
			this->Log(L"Got runtime info.");

			this->Log(L"Trying to get runtime host...");

			runtimeInfo->GetInterface(CLSID_CLRRuntimeHost, IID_ICLRRuntimeHost, reinterpret_cast<LPVOID*>(&runtimeHost));

			if (runtimeHost)
			{
				this->Log(L"Got runtime host.");
			}
			else
			{
				this->Log(L"Could not get runtime host.");
			}

			runtimeInfo->Release();
		}
		else
		{
			this->Log(L"Could not get runtime info.");
		}

		metaHost->Release();
	}
	else
	{
		this->Log(L"Could not get runtime meta host.");
	}

	return runtimeHost;
}

int NetFrameworkExecutor::Execute(LPCWSTR pwzAssemblyPath, LPCWSTR pwzTypeName, LPCWSTR pwzMethodName, LPCWSTR pwzArgument, DWORD* pReturnValue)
{
	auto host = GetNETFullCLRRuntimeHost();

	if (!host)
	{
		return E_FAIL;
	}

	this->Log(L"Trying to ExecuteInDefaultAppDomain...");

	const auto hr = host->ExecuteInDefaultAppDomain(pwzAssemblyPath, pwzTypeName, pwzMethodName, pwzArgument, pReturnValue);

	this->Log(L"ExecuteInDefaultAppDomain finished.");

	host->Release();

	return hr;
}
