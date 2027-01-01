#include "ota_request.h"
#include <string.h>

static int hex_digit(char c){
    if(c>='0'&&c<='9')return c-'0';
    if(c>='a'&&c<='f')return c-'a'+10;
    return -1;
}
bool ota_request_validate(const char *id,const char *hash,double expires,time_t now,ota_request_t *out){
    if(!out||!id||!hash||strlen(id)!=32||strlen(hash)!=64||now<1700000000||
       !(expires>=now&&expires<=now+60)||expires!=(double)(time_t)expires)return false;
    for(int i=0;i<32;i++)if(hex_digit(id[i])<0)return false;
    ota_request_t result={0};
    for(int i=0;i<32;i++){
        int upper=hex_digit(hash[2*i]),lower=hex_digit(hash[2*i+1]);
        if(upper<0||lower<0)return false;
        result.hash[i]=(uint8_t)(upper*16+lower);
    }
    memcpy(result.id,id,32);*out=result;return true;
}
void ota_hash_hex(const uint8_t hash[32],char out[65]){
    static const char digits[]="0123456789abcdef";
    for(int i=0;i<32;i++){out[2*i]=digits[hash[i]>>4];out[2*i+1]=digits[hash[i]&15];}
    out[64]=0;
}
