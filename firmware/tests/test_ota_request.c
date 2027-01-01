#include "ota_request.h"
#include <assert.h>
#include <math.h>
#include <stdio.h>
#include <string.h>
int main(void){
    const char *id="0123456789abcdef0123456789abcdef";
    const char *hash="0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    const time_t now=1798810000;
    ota_request_t request;char out[65];
    assert(ota_request_validate(id,hash,now+45,now,&request));
    assert(!strcmp(id,request.id));
    ota_hash_hex(request.hash,out);assert(!strcmp(out,hash));
    assert(!ota_request_validate(id,hash,now-1,now,&request));
    assert(!ota_request_validate(id,hash,now+61,now,&request));
    assert(!ota_request_validate(id,hash,now+0.5,now,&request));
    assert(!ota_request_validate(id,hash,NAN,now,&request));
    assert(!ota_request_validate(id,hash,45,0,&request));
    assert(!ota_request_validate("short",hash,now+1,now,&request));
    assert(!ota_request_validate(id,"bad",now+1,now,&request));
    assert(!ota_request_validate(id,"g123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",now+1,now,&request));
    puts("OTA request expiry, exact SHA identity and strict lowercase hex validation passed");
}
