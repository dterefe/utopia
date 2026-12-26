#define FOLIO_TEST
#include "Namespace.cpp"
#include <cassert>
#include <cstdio>
static wstring request(wstring msg){
 if(msg==L"browse")return L"k/Class/a\t1\tPerson\tClass\tExample\tDescription\r\nk/Entity/b\t0\tPerson\tEntity\tExample\tClass\r\n";
 if(msg==L"browse\tk/Class/a")return L"k/Entity/m\t1\tAda\tEntity\tExample\tPerson";
 if(msg==L"rename\tk/Class/a\tPerson\tAuthor")return L"k/Class/a\t1\tAuthor\tClass\tExample\tDescription";
 return {};
}
int main(){
 CoInitialize(nullptr);
 IClassFactory* f=nullptr;
 assert(SUCCEEDED(DllGetClassObject(cls,IID_PPV_ARGS(&f))));
 IShellFolder2* folder=nullptr;
 assert(SUCCEEDED(f->CreateInstance(nullptr,IID_PPV_ARGS(&folder))));
 f->Release();
 IEnumIDList* en=nullptr;folder->EnumObjects(nullptr,SHCONTF_FOLDERS|SHCONTF_NONFOLDERS,&en);
 PITEMID_CHILD p[2]{},next=nullptr;ULONG got=0;
 assert(en->Next(2,p,&got)==S_OK&&got==2);
 assert(folder->CompareIDs(SHCIDS_CANONICALONLY,p[0],p[1])!=0);
 SFGAOF mask=SFGAO_FILESYSTEM|SFGAO_FOLDER|SFGAO_CANRENAME;
 PCUITEMID_CHILD a=p[0];folder->GetAttributesOf(1,&a,&mask);assert(mask==(SFGAO_CANRENAME|SFGAO_FOLDER));
 IShellFolder* sub=nullptr;
 assert(SUCCEEDED(folder->BindToObject(a,nullptr,IID_PPV_ARGS(&sub))));
 IEnumIDList* members=nullptr;sub->EnumObjects(nullptr,SHCONTF_NONFOLDERS,&members);
 PITEMID_CHILD member=nullptr;assert(members->Next(1,&member,nullptr)==S_OK);
 assert(field(decode(member),2)==L"Ada");CoTaskMemFree(member);members->Release();sub->Release();
 assert(SUCCEEDED(folder->SetNameOf(nullptr,p[0],L"Author",SHGDN_NORMAL,&next)));
 assert(folder->CompareIDs(SHCIDS_CANONICALONLY,next,p[0])==0);
 assert(field(decode(next),2)==L"Author");
 assert(FAILED(folder->SetNameOf(nullptr,p[1],L"Author",SHGDN_NORMAL,nullptr)));
 for(auto x:p)CoTaskMemFree(x);CoTaskMemFree(next);en->Release();folder->Release();
 assert(DllCanUnloadNow()==S_OK);CoUninitialize();puts("Passed COM activation, enumeration, non-filesystem flags, duplicate labels, rename, permissions and lifetime");
}
