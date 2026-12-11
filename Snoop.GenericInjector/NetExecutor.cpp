#include "pch.h"
#include "NetExecutor.h"

// Returns the ICLRRuntimeHost instance or nullptr on failure.
ICLRRuntimeHost* NetExecutor::GetNETCoreCLRRuntimeHost()
{
	this->Log(L"Getting handle for coreclr.dll...");
	auto* const coreCLRModule = ::GetModuleHandle(L"coreclr.dll");

	if (!coreCLRModule)
	{
		this->Log(L"Could not get handle for coreclr.dll.");
		return nullptr;
	}

	this->Log(L"Got handle for coreclr.dll.");

	this->Log(L"Getting handle for GetCLRRuntimeHost...");

	const auto pfnGetCLRRuntimeHost = reinterpret_cast<FnGetCLRRuntimeHost>(::GetProcAddress(coreCLRModule, "GetCLRRuntimeHost"));
	if (!pfnGetCLRRuntimeHost)
	{
		this->Log(L"Could not get handle for GetCLRRuntimeHost.");
		return nullptr;
	}

	this->Log(L"Got handle for GetCLRRuntimeHost.");

	this->Log(L"Trying to get runtime host...");

	ICLRRuntimeHost* clrRuntimeHost = nullptr;
	const auto hr = pfnGetCLRRuntimeHost(IID_ICLRRuntimeHost, reinterpret_cast<IUnknown**>(&clrRuntimeHost));

	if (FAILED(hr)) 
	{
		this->Log(L"Could not get runtime host.");
		return nullptr;
	}

	this->Log(L"Got runtime host.");

	return clrRuntimeHost;
}

int NetExecutor::Execute(LPCWSTR pwzAssemblyPath, LPCWSTR pwzTypeName, LPCWSTR pwzMethodName,	LPCWSTR pwzArgument, DWORD* pReturnValue)
{
	auto* host = GetNETCoreCLRRuntimeHost();

	if (!host)
	{
		return E_FAIL;
	}

	this->Log(L"Trying to run ExecuteInDefaultAppDomain...");

	const auto hr = host->ExecuteInDefaultAppDomain(pwzAssemblyPath, pwzTypeName, pwzMethodName, pwzArgument, pReturnValue);

	this->Log(L"ExecuteInDefaultAppDomain finished.");

	host->Release();

	return hr;
}
