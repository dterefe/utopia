#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <propkey.h>
#include <propvarutil.h>
#include <string>
#include <vector>
#include <algorithm>
#include <new>
using std::wstring;
using Rows=std::vector<wstring>;
static const CLSID cls={0xb9ce78ae,0x609b,0x4a77,{0x85,0xdd,0x63,0x25,0x45,0x95,0xbc,0x33}};
static LONG count=0;
struct Life{LONG refs=1;Life(){InterlockedIncrement(&count);}~Life(){InterlockedDecrement(&count);}};
#define RC ULONG STDMETHODCALLTYPE AddRef() override{return InterlockedIncrement(&refs);} ULONG STDMETHODCALLTYPE Release() override{auto r=InterlockedDecrement(&refs);if(!r)delete this;return r;}
struct Handle{HANDLE h;~Handle(){if(h&&h!=INVALID_HANDLE_VALUE)CloseHandle(h);}};
static bool transfer(HANDLE h,void* data,DWORD n,bool sending,ULONGLONG deadline){
 Handle ev{CreateEventW(nullptr,TRUE,FALSE,nullptr)};if(!ev.h)return false;
 auto p=static_cast<BYTE*>(data);
 while(n){
  OVERLAPPED o{};o.hEvent=ev.h;ResetEvent(ev.h);DWORD done=0;
  auto now=GetTickCount64();if(now>=deadline)return false;
  BOOL ok=sending?WriteFile(h,p,n,&done,&o):ReadFile(h,p,n,&done,&o);
  if(!ok){
   if(GetLastError()!=ERROR_IO_PENDING)return false;
   if(WaitForSingleObject(ev.h,DWORD(deadline-now))!=WAIT_OBJECT_0){
    CancelIoEx(h,&o);GetOverlappedResult(h,&o,&done,TRUE);return false;
   }
   if(!GetOverlappedResult(h,&o,&done,FALSE))return false;
  }
  if(!done)return false;p+=done;n-=done;
 }
 return true;
}
#ifdef FOLIO_TEST
static wstring request(wstring msg);
#else
static wstring request(wstring msg){
 DWORD pid=0,cb=4;
 if(RegGetValueW(HKEY_CURRENT_USER,L"Software\\Utopia\\Folio",L"Process",RRF_RT_REG_DWORD,nullptr,&pid,&cb)||!pid)return {};
 wstring pipe=L"\\\\.\\pipe\\Folio.Shell."+std::to_wstring(pid);
 Handle h{CreateFileW(pipe.c_str(),GENERIC_READ|GENERIC_WRITE,0,nullptr,OPEN_EXISTING,
    FILE_FLAG_OVERLAPPED|SECURITY_SQOS_PRESENT|SECURITY_IDENTIFICATION,nullptr)};
 ULONG actual=0;
 if(h.h==INVALID_HANDLE_VALUE||!GetNamedPipeServerProcessId(h.h,&actual)||pid!=actual)return {};
 auto end=GetTickCount64()+(msg.rfind(L"rename\t",0)==0?20000:1500);
 DWORD n=DWORD(msg.size()*2);
 if(!transfer(h.h,&n,4,true,end)||!transfer(h.h,msg.data(),n,true,end)||
    !transfer(h.h,&n,4,false,end)||n%2||n>16777216)return {};
 wstring reply(n/2,0);if(!transfer(h.h,reply.data(),n,false,end))return {};
 return reply;
}
#endif
static wstring field(const wstring &s,int k){
 size_t i=0;while(k--){i=s.find(L'\t',i);if(i==wstring::npos)return {};i++;}
 return s.substr(i,s.find(L'\t',i)-i);
}
static wstring decode(PCUITEMID_CHILD p){
 if(!p||p->mkid.cb<6||p->mkid.cb%2||p->mkid.abID[0]!=0x55||p->mkid.abID[1]!=0x54)return {};
 wstring s((p->mkid.cb-4)/2,0);memcpy(s.data(),p->mkid.abID+2,s.size()*2);return s;
}
static PITEMID_CHILD encode(const wstring &s){
 if(s.empty()||s.size()>32000)return nullptr;
 auto cb=4+s.size()*2;auto p=(PITEMID_CHILD)CoTaskMemAlloc(cb+2);if(!p)return nullptr;
 p->mkid.cb=USHORT(cb);p->mkid.abID[0]=0x55;p->mkid.abID[1]=0x54;
 memcpy(p->mkid.abID+2,s.data(),s.size()*2);memset((BYTE*)p+cb,0,2);return p;
}
static HRESULT str(const wstring &s,STRRET* out){out->uType=STRRET_WSTR;return SHStrDupW(s.c_str(),&out->pOleStr);}
struct Enum final:IEnumIDList,Life{
 Rows rows;size_t pos=0;
 RC
 HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id,void**p)override{
  *p=nullptr;if(id!=IID_IUnknown&&id!=IID_IEnumIDList)return E_NOINTERFACE;
  *p=static_cast<IEnumIDList*>(this);AddRef();return S_OK;
 }
 HRESULT STDMETHODCALLTYPE Next(ULONG n,PITEMID_CHILD* out,ULONG* got)override{
  ULONG i=0;while(i<n&&pos<rows.size()){
   auto p=encode(rows[pos]);if(!p)break;out[i++]=p;pos++;
  }
  if(got)*got=i;return i==n?S_OK:S_FALSE;
 }
 HRESULT STDMETHODCALLTYPE Skip(ULONG n)override{auto m=std::min<size_t>(n,rows.size()-pos);pos+=m;return m==n?S_OK:S_FALSE;}
 HRESULT STDMETHODCALLTYPE Reset()override{pos=0;return S_OK;}
 HRESULT STDMETHODCALLTYPE Clone(IEnumIDList**p)override{auto e=new Enum;e->rows=rows;e->pos=pos;*p=e;return S_OK;}
};
static bool container(const wstring &row){
 auto type=field(row,3);return type==L"Class"||type==L"Knowledge base";
}
struct Action final:IContextMenu,Life{
 wstring key;
 PIDLIST_ABSOLUTE path;
 bool entity,kb;
 Action(const wstring& row,PCIDLIST_ABSOLUTE root,PCUITEMID_CHILD p):key(field(row,0)),
 path(container(row)?ILCombine(root,p):nullptr),entity(field(row,3)==L"Entity"),kb(field(row,3)==L"Knowledge base"){}
 ~Action(){CoTaskMemFree(path);}
 RC
 HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id,void**p)override{
  *p=nullptr;if(id!=IID_IUnknown&&id!=IID_IContextMenu)return E_NOINTERFACE;
  *p=static_cast<IContextMenu*>(this);AddRef();return S_OK;
 }
 HRESULT STDMETHODCALLTYPE QueryContextMenu(HMENU m,UINT i,UINT first,UINT last,UINT flags)override{
  if(first>last||flags&CMF_NOVERBS)return S_OK;
  InsertMenuW(m,i,MF_BYPOSITION|MF_STRING,first,path?L"&Explore":L"&Open in Utopia");SetMenuDefaultItem(m,first,FALSE);
  if(first==last||(!path&&!entity)||flags&CMF_DEFAULTONLY)return 1;
  InsertMenuW(m,i+1,MF_BYPOSITION|MF_STRING,first+1,entity?L"&Properties":kb?L"Open &library":L"Open in &Utopia");return 2;
 }
 HRESULT STDMETHODCALLTYPE InvokeCommand(LPCMINVOKECOMMANDINFO cmd)override{
  int id=IS_INTRESOURCE(cmd->lpVerb)?LOWORD(cmd->lpVerb):!lstrcmpiA(cmd->lpVerb,"open")?0:
   !lstrcmpiA(cmd->lpVerb,entity?"properties":"utopia")?1:-1;
  if(id<0||id>1)return E_INVALIDARG;
  if(!id&&path)return SHOpenFolderAndSelectItems(path,0,nullptr,0);
  if(id&&entity)return request(L"properties\t"+key)==L"OK"?S_OK:E_FAIL;
  return request(L"open\t"+key)==L"OK"?S_OK:E_FAIL;
 }
 HRESULT STDMETHODCALLTYPE GetCommandString(UINT_PTR id,UINT flags,UINT*,LPSTR out,UINT size)override{
  if(id>1)return E_INVALIDARG;
  if(flags==GCS_VERBW)lstrcpynW((LPWSTR)out,id?(entity?L"properties":L"utopia"):L"open",size);
  else if(flags==GCS_VERBA)lstrcpynA(out,id?(entity?"properties":"utopia"):"open",size);else return E_NOTIMPL;return S_OK;
 }
};
static const PROPERTYKEY columns[]={PKEY_ItemNameDisplay,PKEY_ItemTypeText,{cls,2},{cls,3},{cls,4}};
static const wchar_t* labels[]={L"Name",L"Utopia type",L"Knowledge base",L"Details",L"Identity"};
static const int fields[]={2,3,4,5,0};
struct ObjectStore final:IShellFolder2,IPersistFolder2,Life{
 PIDLIST_ABSOLUTE root=nullptr;
 ~ObjectStore(){CoTaskMemFree(root);}
 RC
 HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id,void**p)override{
  *p=nullptr;
  if(id==IID_IUnknown||id==IID_IShellFolder||id==IID_IShellFolder2)*p=static_cast<IShellFolder2*>(this);
  else if(id==IID_IPersist||id==IID_IPersistFolder||id==IID_IPersistFolder2)*p=static_cast<IPersistFolder2*>(this);
  else return E_NOINTERFACE;AddRef();return S_OK;
 }
 HRESULT STDMETHODCALLTYPE GetClassID(CLSID*p)override{*p=cls;return S_OK;}
 HRESULT STDMETHODCALLTYPE Initialize(PCIDLIST_ABSOLUTE path)override{CoTaskMemFree(root);root=ILCloneFull(path);return root?S_OK:E_OUTOFMEMORY;}
 HRESULT STDMETHODCALLTYPE GetCurFolder(PIDLIST_ABSOLUTE*out)override{*out=ILCloneFull(root);return *out?S_OK:E_FAIL;}
 HRESULT STDMETHODCALLTYPE ParseDisplayName(HWND,IBindCtx*,LPWSTR name,ULONG* eaten,PIDLIST_RELATIVE*out,ULONG* attrs)override{
  *out=nullptr;IEnumIDList* en=nullptr;auto hr=EnumObjects(nullptr,SHCONTF_FOLDERS|SHCONTF_NONFOLDERS,&en);if(FAILED(hr))return hr;
  wstring part(name);auto split=part.find(L'\\');part=part.substr(0,split);
  PITEMID_CHILD p;while(en->Next(1,&p,nullptr)==S_OK){
   auto row=decode(p);if(field(row,0)==part){*out=p;break;}CoTaskMemFree(p);
  }en->Release();if(!*out)return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
  if(split!=wstring::npos){
   IShellFolder* sub=nullptr;auto first=*out;*out=nullptr;
   hr=BindToObject(first,nullptr,IID_PPV_ARGS(&sub));
   if(SUCCEEDED(hr)){
    PIDLIST_RELATIVE tail=nullptr;hr=sub->ParseDisplayName(nullptr,nullptr,name+split+1,nullptr,&tail,attrs);
    if(SUCCEEDED(hr)){*out=ILCombine(first,tail);if(!*out)hr=E_OUTOFMEMORY;}
    CoTaskMemFree(tail);sub->Release();
   }
   CoTaskMemFree(first);if(eaten&&SUCCEEDED(hr))*eaten=lstrlenW(name);return hr;
  }
  if(eaten)*eaten=lstrlenW(name);if(attrs){PCUITEMID_CHILD child=*out;GetAttributesOf(1,&child,attrs);}return S_OK;
 }
 HRESULT STDMETHODCALLTYPE EnumObjects(HWND,SHCONTF flags,IEnumIDList**out)override{
  auto e=new Enum;*out=e;
  if(flags&(SHCONTF_FOLDERS|SHCONTF_NONFOLDERS)){
   auto scope=root?field(decode(ILFindLastID(root)),0):wstring();
   auto data=request(scope.empty()?L"browse":L"browse\t"+scope);size_t start=0;
   while(start<data.size()){
    auto stop=data.find_first_of(L"\r\n",start);
    auto row=data.substr(start,stop-start);
    if(row.size()<32000&&std::count(row.begin(),row.end(),L'\t')==5&&(flags&(container(row)?SHCONTF_FOLDERS:SHCONTF_NONFOLDERS)))e->rows.push_back(std::move(row));
    if(stop==wstring::npos)break;start=stop+1;
   }
  }return S_OK;
 }
 HRESULT STDMETHODCALLTYPE BindToObject(PCUIDLIST_RELATIVE p,IBindCtx* ctx,REFIID id,void**out)override{
  *out=nullptr;if(!container(decode(p)))return E_NOINTERFACE;
  auto first=ILCloneFirst(p);if(!first)return E_OUTOFMEMORY;
  auto abs=ILCombine(root,first);CoTaskMemFree(first);if(!abs)return E_OUTOFMEMORY;
  auto sub=new ObjectStore;auto hr=sub->Initialize(abs);CoTaskMemFree(abs);
  auto rest=ILNext(p);
  if(SUCCEEDED(hr))hr=ILIsEmpty(rest)?sub->QueryInterface(id,out):sub->BindToObject(rest,ctx,id,out);
  sub->Release();return hr;
 }
 HRESULT STDMETHODCALLTYPE BindToStorage(PCUIDLIST_RELATIVE,IBindCtx*,REFIID,void**p)override{*p=nullptr;return E_NOINTERFACE;}
 HRESULT STDMETHODCALLTYPE CompareIDs(LPARAM flags,PCUIDLIST_RELATIVE a,PCUIDLIST_RELATIVE b)override{
  auto x=decode(a),y=decode(b);auto i=LOWORD(flags);
  int r=0;if(!(flags&SHCIDS_CANONICALONLY)&&i<5)r=lstrcmpiW(field(x,fields[i]).c_str(),field(y,fields[i]).c_str());
  if(!r)r=field(x,0).compare(field(y,0));return (USHORT)(r<0?-1:r>0?1:0);
 }
 HRESULT STDMETHODCALLTYPE CreateViewObject(HWND,REFIID id,void**p)override{
  *p=nullptr;if(id!=IID_IShellView)return E_NOINTERFACE;
  SFV_CREATE v={sizeof(v),this,nullptr,nullptr};return SHCreateShellFolderView(&v,(IShellView**)p);
 }
 HRESULT STDMETHODCALLTYPE GetAttributesOf(UINT n,PCUITEMID_CHILD_ARRAY ids,SFGAOF*mask)override{
  if(!n){*mask&=SFGAO_FOLDER|SFGAO_BROWSABLE;return S_OK;}
  SFGAOF f=SFGAO_CANRENAME|SFGAO_FOLDER|SFGAO_BROWSABLE|SFGAO_HASPROPSHEET;
  for(UINT i=0;i<n;++i){
   auto row=decode(ids[i]);if(field(row,1)!=L"1")f&=~SFGAO_CANRENAME;
   if(!container(row))f&=~(SFGAO_FOLDER|SFGAO_BROWSABLE);
   if(field(row,3)!=L"Entity")f&=~SFGAO_HASPROPSHEET;
  }
  *mask&=f;return S_OK;
 }
 HRESULT STDMETHODCALLTYPE GetUIObjectOf(HWND,UINT n,PCUITEMID_CHILD_ARRAY ids,REFIID id,UINT*,void**p)override{
  *p=nullptr;if(n!=1)return E_NOINTERFACE;auto row=decode(ids[0]);if(row.empty())return E_INVALIDARG;
  if(id==IID_IContextMenu){*p=static_cast<IContextMenu*>(new Action(row,root,ids[0]));return S_OK;}
  return E_NOINTERFACE;
 }
 HRESULT STDMETHODCALLTYPE GetDisplayNameOf(PCUITEMID_CHILD item,SHGDNF flags,STRRET*out)override{
  auto row=decode(item);if(row.empty())return E_INVALIDARG;
  if(flags&SHGDN_FORPARSING){
   wstring prefix=(flags&SHGDN_INFOLDER)?L"":L"::{B9CE78AE-609B-4A77-85DD-63254595BC33}\\";
   if(!prefix.empty()&&root)for(auto p=root;!ILIsEmpty(p);p=ILNext(p)){
    auto parent=decode(p);if(!parent.empty())prefix+=field(parent,0)+L"\\";
   }
   return str(prefix+field(row,0),out);
  }return str(field(row,2),out);
 }
 HRESULT STDMETHODCALLTYPE SetNameOf(HWND,PCUITEMID_CHILD p,LPCWSTR name,SHGDNF,PITEMID_CHILD*out)override{
  if(out)*out=nullptr;auto row=decode(p);
  if(!name||field(row,1)!=L"1"||!name[0]||wcspbrk(name,L"\t\r\n"))return E_ACCESSDENIED;
  auto reply=request(L"rename\t"+field(row,0)+L"\t"+field(row,2)+L"\t"+name);
  if(reply.empty()||field(reply,0)!=field(row,0))return E_FAIL;
  auto next=encode(reply);if(!next)return E_OUTOFMEMORY;
  if(root){auto x=ILCombine(root,p),y=ILCombine(root,next);if(x&&y)SHChangeNotify(container(row)?SHCNE_RENAMEFOLDER:SHCNE_RENAMEITEM,SHCNF_IDLIST,x,y);CoTaskMemFree(x);CoTaskMemFree(y);}
  if(out)*out=next;else CoTaskMemFree(next);return S_OK;
 }
 HRESULT STDMETHODCALLTYPE GetDefaultSearchGUID(GUID*)override{return E_NOTIMPL;}
 HRESULT STDMETHODCALLTYPE EnumSearches(IEnumExtraSearch**p)override{*p=nullptr;return E_NOTIMPL;}
 HRESULT STDMETHODCALLTYPE GetDefaultColumn(DWORD,ULONG* sort,ULONG* display)override{*sort=*display=0;return S_OK;}
 HRESULT STDMETHODCALLTYPE GetDefaultColumnState(UINT i,SHCOLSTATEF*f)override{if(i>=5)return E_INVALIDARG;*f=(SHCOLSTATEF)(SHCOLSTATE_TYPE_STR|(i<4?SHCOLSTATE_ONBYDEFAULT:0));return S_OK;}
 HRESULT STDMETHODCALLTYPE GetDetailsEx(PCUITEMID_CHILD p,const SHCOLUMNID*k,VARIANT*v)override{
  VariantInit(v);for(int i=0;i<5;i++)if(IsEqualPropertyKey(*k,columns[i])){
   v->bstrVal=SysAllocString(field(decode(p),fields[i]).c_str());v->vt=VT_BSTR;return S_OK;}
  return E_NOTIMPL;
 }
 HRESULT STDMETHODCALLTYPE GetDetailsOf(PCUITEMID_CHILD p,UINT i,SHELLDETAILS*out)override{
  if(i>=5)return E_INVALIDARG;out->fmt=LVCFMT_LEFT;out->cxChar=i==0?30:20;
  return str(p?field(decode(p),fields[i]):wstring(labels[i]),&out->str);
 }
 HRESULT STDMETHODCALLTYPE MapColumnToSCID(UINT i,SHCOLUMNID*k)override{if(i>=5)return E_INVALIDARG;*k=columns[i];return S_OK;}
};
struct Factory final:IClassFactory,Life{
 RC
 HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id,void**p)override{
  *p=nullptr;if(id!=IID_IUnknown&&id!=IID_IClassFactory)return E_NOINTERFACE;*p=this;AddRef();return S_OK;
 }
 HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown*outer,REFIID id,void**p)override{
  if(outer)return CLASS_E_NOAGGREGATION;auto f=new ObjectStore;auto hr=f->QueryInterface(id,p);f->Release();return hr;
 }
 HRESULT STDMETHODCALLTYPE LockServer(BOOL lock)override{if(lock)InterlockedIncrement(&count);else InterlockedDecrement(&count);return S_OK;}
};
extern "C" __declspec(dllexport) HRESULT WINAPI DllGetClassObject(REFCLSID c,REFIID id,void**p){
 if(c!=cls)return CLASS_E_CLASSNOTAVAILABLE;auto f=new Factory;auto hr=f->QueryInterface(id,p);f->Release();return hr;
}
extern "C" __declspec(dllexport) HRESULT WINAPI DllCanUnloadNow(){return count?S_FALSE:S_OK;}
