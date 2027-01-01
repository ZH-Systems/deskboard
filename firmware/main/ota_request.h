#pragma once
#include <stdbool.h>
#include <stdint.h>
#include <time.h>

typedef struct {
    char id[33];
    uint8_t hash[32];
} ota_request_t;

bool ota_request_validate(const char *id,const char *hash,double expires,time_t now,ota_request_t *out);
void ota_hash_hex(const uint8_t hash[32],char out[65]);
