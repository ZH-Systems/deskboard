#pragma once
#include <stdbool.h>
#include "cJSON.h"
void dashboard_init(void);
void dashboard_update(const char *host,const char *kind,const cJSON *data);
void dashboard_tick(bool connected,bool clock_ready);
bool send_command(const char *host,const char *action,char *request_id,unsigned id_size);
bool start_ota(void);
const char *ota_status(void);
bool ota_busy(void);
