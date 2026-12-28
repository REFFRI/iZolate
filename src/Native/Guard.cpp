#include <winsock2.h>
#include <windows.h>
#include <iphlpapi.h>
#include <fwpmu.h>
#include <stdio.h>
#pragma comment(lib,"fwpuclnt")
#pragma comment(lib,"iphlpapi")
#pragma comment(lib,"ole32")
// One private sublayer. All changes to the lock set are atomic.
static GUID layer={0x32532037,0x9106,0x423e,{0xba,0x88,0x04,0xbd,0x92,0x9a,0x11,0xf5}};
static GUID owner={0x2cb9426d,0xc9ac,0x4967,{0xa5,0xa0,0x22,0xc9,0x18,0x22,0x57,0xaf}};
#define CHECK(x) do {DWORD e=(x);if(e) {fwprintf(stderr,L"WFP %08lx (line %d)",e,__LINE__);return 1;}}while(0)
#include "Status.h"
int wmain(int argc,wchar_t**argv){
 if(argc<2)return 2;
 if(argc==2 && !wcscmp(argv[1],L"status"))return reportStatus();
 bool live=!wcscmp(argv[1],L"live");
 bool offline=!wcscmp(argv[1],L"offline");
 if(offline){layer.Data1=0x5c147f09;owner.Data1=0x623d7081;}
 if(!offline && !live && wcscmp(argv[1],L"lock") && wcscmp(argv[1],L"clear"))return 2;
 NET_LUID luid{};
 if(live)CHECK(ConvertInterfaceAliasToLuid(L"iZolate",&luid));
 HANDLE engine=nullptr;
 CHECK(FwpmEngineOpen0(nullptr,RPC_C_AUTHN_WINNT,nullptr,nullptr,&engine));
 CHECK(FwpmTransactionBegin0(engine,0));
 FWPM_PROVIDER0 p{};p.providerKey=owner;p.flags=FWPM_PROVIDER_FLAG_PERSISTENT;
 p.displayData.name=(wchar_t*)L"iZolate";
 DWORD result=FwpmProviderAdd0(engine,&p,nullptr);
 if(result!=FWP_E_ALREADY_EXISTS)CHECK(result);
 FWPM_SUBLAYER0 sub{};sub.subLayerKey=layer;sub.providerKey=&owner;
 sub.displayData.name=(wchar_t*)L"iZolate";sub.flags=FWPM_SUBLAYER_FLAG_PERSISTENT;sub.weight=0xfffe;
 result=FwpmSubLayerAdd0(engine,&sub,nullptr);
 if(result!=FWP_E_ALREADY_EXISTS)CHECK(result);
 FWPM_FILTER_ENUM_TEMPLATE0 query{};query.providerKey=&owner; query.actionMask=0xffffffff; query.enumType=FWP_FILTER_ENUM_FULLY_CONTAINED;
 query.flags=FWP_FILTER_ENUM_FLAG_INCLUDE_DISABLED;
 const GUID layers[]={FWPM_LAYER_ALE_AUTH_CONNECT_V4,FWPM_LAYER_ALE_AUTH_CONNECT_V6,FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4,FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6};
 int layerCount=offline?4:2;
 for(int family=0;family<layerCount;family++){
 query.layerKey=layers[family];
 HANDLE iter;CHECK(FwpmFilterCreateEnumHandle0(engine,&query,&iter));
 for(;;){
   FWPM_FILTER0** page=nullptr;UINT32 n=0;
   CHECK(FwpmFilterEnum0(engine,iter,128,&page,&n));
   for(UINT32 i=0;i<n;++i)CHECK(FwpmFilterDeleteById0(engine,page[i]->filterId));
   if(page)FwpmFreeMemory0((void**)&page);
   if(n<128)break;
 }
 CHECK(FwpmFilterDestroyEnumHandle0(engine,iter));
 }
 for(int i=2;i<argc;i++){
  FWP_BYTE_BLOB* id=nullptr;CHECK(FwpmGetAppIdFromFileName0(argv[i],&id));
  FWPM_FILTER_CONDITION0 c[2]{};
  c[0].fieldKey=FWPM_CONDITION_ALE_APP_ID;c[0].matchType=FWP_MATCH_EQUAL;
  c[0].conditionValue.type=FWP_BYTE_BLOB_TYPE;c[0].conditionValue.byteBlob=id;
  c[1].fieldKey=FWPM_CONDITION_IP_LOCAL_INTERFACE;c[1].matchType=FWP_MATCH_NOT_EQUAL;
  c[1].conditionValue.type=FWP_UINT64;c[1].conditionValue.uint64=&luid.Value;
  for(int v=0;v<layerCount;v++){
   FWPM_FILTER0 f{};f.displayData.name=(wchar_t*)L"iZolate isolation";f.subLayerKey=layer;
   f.layerKey=layers[v];
   f.flags=FWPM_FILTER_FLAG_PERSISTENT;f.providerKey=&owner;
   f.weight.type=FWP_EMPTY;f.action.type=FWP_ACTION_BLOCK;f.numFilterConditions=live?2:1;f.filterCondition=c;
   CHECK(FwpmFilterAdd0(engine,&f,nullptr,nullptr));
  }
  FwpmFreeMemory0((void**)&id);
 }
 if(argc==2){CHECK(FwpmSubLayerDeleteByKey0(engine,&layer));CHECK(FwpmProviderDeleteByKey0(engine,&owner));}
 CHECK(FwpmTransactionCommit0(engine));FwpmEngineClose0(engine);return 0;
}

