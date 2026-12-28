// Read-only snapshot of our two WFP providers, in one transaction.
// Results are counts of active blocking filters, never a claim about traffic.
static int reportStatus(){
 HANDLE engine=nullptr;
 CHECK(FwpmEngineOpen0(nullptr,RPC_C_AUTHN_WINNT,nullptr,nullptr,&engine));
 CHECK(FwpmTransactionBegin0(engine,FWPM_TXN_READ_ONLY));
 const GUID layers[]={FWPM_LAYER_ALE_AUTH_CONNECT_V4,FWPM_LAYER_ALE_AUTH_CONNECT_V6,
                      FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4,FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6};
 for(int group=0;group<2;++group){
  GUID provider=owner,sub=layer;
  if(group){provider.Data1=0x623d7081; sub.Data1=0x5c147f09;}
  FWPM_PROVIDER0* info=nullptr;
  DWORD found=FwpmProviderGetByKey0(engine,&provider,&info);
  if(found!=FWP_E_PROVIDER_NOT_FOUND) CHECK(found);
  if(info) FwpmFreeMemory0((void**)&info);
  for(int f=0;f<(group?4:2);f++){
   UINT32 total=0;
   if(found==ERROR_SUCCESS){
    FWPM_FILTER_ENUM_TEMPLATE0 q{};
    q.providerKey=&provider;q.layerKey=layers[f];q.actionMask=0xffffffff;
    q.enumType=FWP_FILTER_ENUM_FULLY_CONTAINED;
    HANDLE it=nullptr;
    CHECK(FwpmFilterCreateEnumHandle0(engine,&q,&it));
    for(;;){
     FWPM_FILTER0** page=nullptr;UINT32 n=0;
     CHECK(FwpmFilterEnum0(engine,it,128,&page,&n));
     for(UINT32 i=0;i<n;++i){
      auto& item=*page[i];
      if(IsEqualGUID(item.subLayerKey,sub) && !(item.flags&FWPM_FILTER_FLAG_DISABLED)
         && item.action.type==FWP_ACTION_BLOCK)total++;
     }
     if(page)FwpmFreeMemory0((void**)&page);
     if(n<128)break;
    }
    CHECK(FwpmFilterDestroyEnumHandle0(engine,it));
   }
   printf("%u ",total);
  }
 }
 CHECK(FwpmTransactionCommit0(engine));
 FwpmEngineClose0(engine);
 return 0;
}
