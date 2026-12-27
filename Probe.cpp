// Read-only: enumerate active Win32 services and existing Windows RAS connections.
// Never open a VPN service for control or start the Remote Access service.
#define UNICODE
#define _UNICODE
#include <winsock2.h>
#include <windows.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
#pragma comment(lib,"iphlpapi")
#pragma comment(lib,"ws2_32")
#include <ras.h>
#include <raserror.h>
#include <string>
#include <vector>
#include <cwctype>
#pragma comment(lib,"advapi32")
#pragma comment(lib,"rasapi32")
static std::wstring lower(const wchar_t* name){
    std::wstring s=name;
    for(auto& c:s)c=(wchar_t)towlower(c);
    return s;
}
int wmain(){
    int result=0;
    bool ras=false;
    auto scm=OpenSCManagerW(nullptr,nullptr,SC_MANAGER_ENUMERATE_SERVICE);
    if(!scm)return 8;
    DWORD resume=0,required=0,count=0;
    std::vector<BYTE> buffer(256*1024);
    for(;;){
        BOOL ok=EnumServicesStatusExW(scm,SC_ENUM_PROCESS_INFO,SERVICE_WIN32,SERVICE_ACTIVE,
            buffer.data(),(DWORD)buffer.size(),&required,&count,&resume,nullptr);
        if(!ok&&(GetLastError()!=ERROR_MORE_DATA||count==0)){result|=8;break;}
        auto list=reinterpret_cast<ENUM_SERVICE_STATUS_PROCESSW*>(buffer.data());
        for(DWORD i=0;i<count;i++){
            const auto key=lower(list[i].lpServiceName);
            const auto name=key+L" "+lower(list[i].lpDisplayName);
            if(name.find(L"zapret")!=name.npos||name.find(L"winws")!=name.npos||name.find(L"запрет")!=name.npos)result|=1;
            if(key.find(L"wireguardtunnel$")==0||key.find(L"amneziawgtunnel$")==0)result|=2;
            if(key==L"rasman"&&list[i].ServiceStatusProcess.dwCurrentState==SERVICE_RUNNING)ras=true;
        }
        if(ok)break;
    }
    CloseServiceHandle(scm);
    if(ras){
        DWORD bytes=sizeof(RASCONNW),n=0;
        std::vector<RASCONNW> links(1);links[0].dwSize=sizeof(RASCONNW);
        DWORD err=RasEnumConnectionsW(links.data(),&bytes,&n);
        if(err==ERROR_BUFFER_TOO_SMALL){
            links.resize((bytes+sizeof(RASCONNW)-1)/sizeof(RASCONNW));
            links[0].dwSize=sizeof(RASCONNW);
            err=RasEnumConnectionsW(links.data(),&bytes,&n);
        }
        if(err)result|=8;
        else for(DWORD i=0;i<n;i++)if(!_wcsicmp(links[i].szDeviceType,RASDT_Vpn))result|=4;
    }
    // Resolve the effective outgoing interface locally. No socket is opened.
    for(const auto* dest:{L"1.1.1.1",L"80.80.80.80",L"149.112.112.112",L"208.67.222.222",L"2606:4700:4700::1111",L"2001:4860:4860::8888"}){
        SOCKADDR_INET remote{};
        if(wcschr(dest,L':')){
            remote.Ipv6.sin6_family=AF_INET6;
            if(InetPtonW(AF_INET6,dest,&remote.Ipv6.sin6_addr)!=1){result|=32;continue;}
        }else{
            remote.Ipv4.sin_family=AF_INET;
            if(InetPtonW(AF_INET,dest,&remote.Ipv4.sin_addr)!=1){result|=32;continue;}
        }
        DWORD index=0;
        auto code=GetBestInterfaceEx(reinterpret_cast<sockaddr*>(&remote),&index);
        if(code==ERROR_NETWORK_UNREACHABLE||code==ERROR_HOST_UNREACHABLE||code==ERROR_NOT_FOUND)continue;
        if(code!=NO_ERROR){result|=32;continue;}
        MIB_IF_ROW2 nic{};nic.InterfaceIndex=index;
        if(GetIfEntry2(&nic)!=NO_ERROR){result|=32;continue;}
        if(lower(nic.Description).find(L"radmin vpn")!=std::wstring::npos)result|=16;
    }
    return result;
}
