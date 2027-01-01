#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <stdatomic.h>
#include <time.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "freertos/queue.h"
#include "esp_event.h"
#include "esp_wifi.h"
#include "esp_netif.h"
#include "nvs_flash.h"
#include "esp_log.h"
#include "esp_sntp.h"
#include "esp_random.h"
#include "esp_system.h"
#include "esp_https_ota.h"
#include "esp_app_desc.h"
#include "esp_ota_ops.h"
#include "esp_timer.h"
#include "mqtt_client.h"
#include "lvgl.h"
#include "board.h"
#include "dashboard.h"
#include "ota_request.h"
#include "sdkconfig.h"
#define ROOT "zatch/v1/agents/"
#define DEVICE_ROOT "zatch/v1/device/"
#define OTA_REQUEST_TOPIC DEVICE_ROOT "ota/request"
#define OTA_RESULT_TOPIC DEVICE_ROOT "ota/result"
#define DEVICE_STATUS_TOPIC DEVICE_ROOT "status"
#define MAX_PAYLOAD 12288
static const char *TAG="zatch";
extern const uint8_t ca_pem_start[] asm("_binary_ca_pem_start");
static esp_mqtt_client_handle_t mqtt;
static atomic_bool online=false, wifi_ready=false, boot_verified=false;
typedef enum { OTA_IDLE, OTA_CONNECTING, OTA_DOWNLOADING, OTA_VERIFYING, OTA_CURRENT, OTA_FAILED, OTA_RESTARTING } ota_state_t;
static atomic_int ota_state=OTA_IDLE;
static QueueHandle_t inbox;
typedef struct { char host[12]; char kind[24]; char *body;} event_t;
static char topic[128];
static char *payload;
static int buf_size;
static bool clock_ok(void){return time(NULL)>1700000000;}
static void wifi_event(void *arg,esp_event_base_t base,int32_t id,void *data){
    (void)arg; (void)data;
    if(base==WIFI_EVENT && id==WIFI_EVENT_STA_START)esp_wifi_connect();
    if(base==WIFI_EVENT && id==WIFI_EVENT_STA_DISCONNECTED){atomic_store(&wifi_ready,false);esp_wifi_connect();}
    if(base==IP_EVENT && id==IP_EVENT_STA_GOT_IP)atomic_store(&wifi_ready,true);
}
static void wifi_init(void){
    ESP_ERROR_CHECK(esp_netif_init());
    ESP_ERROR_CHECK(esp_event_loop_create_default());
    esp_netif_create_default_wifi_sta();
    wifi_init_config_t init=WIFI_INIT_CONFIG_DEFAULT();
    ESP_ERROR_CHECK(esp_wifi_init(&init));
    ESP_ERROR_CHECK(esp_event_handler_register(WIFI_EVENT,ESP_EVENT_ANY_ID,wifi_event,NULL));
    ESP_ERROR_CHECK(esp_event_handler_register(IP_EVENT,IP_EVENT_STA_GOT_IP,wifi_event,NULL));
    wifi_config_t cfg={0};
    snprintf((char*)cfg.sta.ssid,sizeof(cfg.sta.ssid),"%s",CONFIG_ZATCH_WIFI_SSID);
    snprintf((char*)cfg.sta.password,sizeof(cfg.sta.password),"%s",CONFIG_ZATCH_WIFI_PASSWORD);
    ESP_ERROR_CHECK(esp_wifi_set_storage(WIFI_STORAGE_RAM));
    ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));
    ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_STA,&cfg));
    ESP_ERROR_CHECK(esp_wifi_start());
}
static void deliver(void){
    event_t e={0};
    if(!strcmp(topic,OTA_REQUEST_TOPIC)){
        strcpy(e.host,"device");strcpy(e.kind,"ota");e.body=payload;
        if(xQueueSend(inbox,&e,0)==pdTRUE){payload=NULL;return;}
        goto drop;
    }
    if(strncmp(topic,ROOT,strlen(ROOT)))goto drop;
    const char *host=topic+strlen(ROOT);
    const char *separator=strchr(host,'/');
    if(!separator || separator-host>=sizeof(e.host) || strlen(separator+1)>=sizeof(e.kind))goto drop;
    memcpy(e.host,host,separator-host);strcpy(e.kind,separator+1);
    if(strcmp(e.host,"windows")&&strcmp(e.host,"linux"))goto drop;
    e.body=payload;
    if(xQueueSend(inbox,&e,0)==pdTRUE){payload=NULL;return;}
    drop:free(payload);payload=NULL;
}
static void mqtt_event(void *arg,esp_event_base_t base,int32_t id,void *data){
    (void)arg;(void)base;
    esp_mqtt_event_handle_t e=data;
    if(id==MQTT_EVENT_CONNECTED){
        atomic_store(&online,true);
        const char *kinds[]={"status","metrics","services","actions","notifications","results"};
        for(int i=0;i<6;i++){char s[96];snprintf(s,sizeof(s),ROOT "+/%s",kinds[i]);esp_mqtt_client_subscribe(mqtt,s,1);}
        esp_mqtt_client_subscribe(mqtt,OTA_REQUEST_TOPIC,1);
    }else if(id==MQTT_EVENT_DISCONNECTED){
        atomic_store(&online,false);free(payload);payload=NULL;
    }else if(id==MQTT_EVENT_DATA){
        if(e->current_data_offset==0){
            free(payload);payload=NULL;
            if(e->topic_len<=0||e->topic_len>=sizeof(topic)||e->total_data_len<1||e->total_data_len>MAX_PAYLOAD)return;
            memcpy(topic,e->topic,e->topic_len);topic[e->topic_len]=0;
            // Reject retained commands, including any replay after reconnect.
            if(!strcmp(topic,OTA_REQUEST_TOPIC)&&(e->retain||e->total_data_len>512))return;
            buf_size=e->total_data_len;payload=malloc(buf_size+1);
        }
        if(!payload||e->current_data_offset<0||e->data_len<0||e->current_data_offset+e->data_len>buf_size)return;
        memcpy(payload+e->current_data_offset,e->data,e->data_len);
        if(e->current_data_offset+e->data_len==buf_size){payload[buf_size]=0;deliver();}
    }
}
static void network(void *unused){
    (void)unused;
    if(!CONFIG_ZATCH_WIFI_SSID[0]||!CONFIG_ZATCH_BROKER_HOST[0]||!CONFIG_ZATCH_BROKER_PASSWORD[0]){
        ESP_LOGW(TAG,"Set credentials using idf.py menuconfig");vTaskDelete(NULL);return;
    }
    wifi_init();
    while(!atomic_load(&wifi_ready))vTaskDelay(pdMS_TO_TICKS(500));
    setenv("TZ",CONFIG_ZATCH_TIMEZONE,1);tzset();
    esp_sntp_setoperatingmode(SNTP_OPMODE_POLL);
    esp_sntp_setservername(0,CONFIG_ZATCH_NTP_SERVER);
    esp_sntp_init();
    while(!clock_ok())vTaskDelay(pdMS_TO_TICKS(500));
    esp_mqtt_client_config_t cfg={
        .broker={.address={.hostname=CONFIG_ZATCH_BROKER_HOST,.port=CONFIG_ZATCH_BROKER_PORT,.transport=MQTT_TRANSPORT_OVER_SSL},
            .verification={.certificate=(const char*)ca_pem_start}},
        .credentials={.username="display",.client_id="zatch-display",.authentication={.password=CONFIG_ZATCH_BROKER_PASSWORD}},
        .session={.keepalive=30},.buffer={.size=4096,.out_size=1024}};
    mqtt=esp_mqtt_client_init(&cfg);
    ESP_ERROR_CHECK(esp_mqtt_client_register_event(mqtt,ESP_EVENT_ANY_ID,mqtt_event,NULL));
    ESP_ERROR_CHECK(esp_mqtt_client_start(mqtt));
    vTaskDelete(NULL);
}
bool send_command(const char *host,const char *action,char *request_id,unsigned id_size){
    if(!atomic_load(&online)||!clock_ok()||!mqtt||id_size<17)return false;
    if(strcmp(host,"windows")&&strcmp(host,"linux"))return false;
    snprintf(request_id,id_size,"%08lx%08lx",(unsigned long)esp_random(),(unsigned long)esp_random());
    cJSON *msg=cJSON_CreateObject();if(!msg)return false;
    cJSON_AddNumberToObject(msg,"v",1);cJSON_AddStringToObject(msg,"id",request_id);
    cJSON_AddStringToObject(msg,"action",action);cJSON_AddNumberToObject(msg,"expires",time(NULL)+25);
    char *json=cJSON_PrintUnformatted(msg);
    char path[96];snprintf(path,sizeof(path),ROOT "%s/commands",host);
    int result=json?esp_mqtt_client_enqueue(mqtt,path,json,0,1,0,true):-1;
    free(json);cJSON_Delete(msg);return result>=0;
}
const char *ota_status(void){
    switch(atomic_load(&ota_state)){
        case OTA_CONNECTING:return "Connecting to update server...";
        case OTA_DOWNLOADING:return "Downloading firmware. Keep power connected.";
        case OTA_VERIFYING:return "Verifying firmware...";
        case OTA_CURRENT:return "Firmware is already current.";
        case OTA_FAILED:return "Update failed. Check server and serial log; retry safely.";
        case OTA_RESTARTING:return "Update verified. Restarting...";
        default:return "Ready to install an approved update.";
    }
}
// A short prefix of the actual app ELF SHA identifies the published build,
// independent of version strings or which OTA slot contains it.
static void log_app(const char *prefix,const esp_app_desc_t *app){
    ESP_LOGI(TAG,"%s: %.31s build %02x%02x%02x%02x%02x%02x",prefix,app->version,
             app->app_elf_sha256[0],app->app_elf_sha256[1],app->app_elf_sha256[2],
             app->app_elf_sha256[3],app->app_elf_sha256[4],app->app_elf_sha256[5]);
}
static void publish_device_json(const char *path,cJSON *msg,bool retain){
    if(!msg)return;
    cJSON_AddNumberToObject(msg,"v",1);
    cJSON_AddNumberToObject(msg,"ts",time(NULL));
    char *json=cJSON_PrintUnformatted(msg);
    if(json&&mqtt&&atomic_load(&online))esp_mqtt_client_enqueue(mqtt,path,json,0,1,retain,true);
    free(json);cJSON_Delete(msg);
}
static void ota_result(const ota_request_t *request,const char *state,const char *message){
    if(!request||!request->id[0])return;
    cJSON *msg=cJSON_CreateObject();if(!msg)return;
    cJSON_AddStringToObject(msg,"id",request->id);
    cJSON_AddStringToObject(msg,"state",state);
    cJSON_AddStringToObject(msg,"message",message);
    publish_device_json(OTA_RESULT_TOPIC,msg,false);
}
static void publish_device_status(void){
    const esp_app_desc_t *app=esp_app_get_description();
    const esp_partition_t *slot=esp_ota_get_running_partition();
    char hash[65];ota_hash_hex(app->app_elf_sha256,hash);
    cJSON *msg=cJSON_CreateObject();if(!msg)return;
    cJSON_AddStringToObject(msg,"version",app->version);
    cJSON_AddStringToObject(msg,"elf_sha256",hash);
    cJSON_AddStringToObject(msg,"slot",slot?slot->label:"unknown");
    cJSON_AddBoolToObject(msg,"verified",atomic_load(&boot_verified));
    cJSON_AddBoolToObject(msg,"busy",ota_busy());
    publish_device_json(DEVICE_STATUS_TOPIC,msg,true);
}
static void ota_task(void *argument){
    ota_request_t request={0};
    if(argument){request=*(ota_request_t*)argument;free(argument);}
    char url[256];
    const char *configured=CONFIG_ZATCH_OTA_URL;
    int len=configured[0]?snprintf(url,sizeof(url),"%s",configured):
        snprintf(url,sizeof(url),"https://%s:8443/firmware.bin",CONFIG_ZATCH_BROKER_HOST);
    esp_https_ota_handle_t handle=NULL;
    esp_err_t err=ESP_ERR_INVALID_ARG;
    if(len<0||(size_t)len>=sizeof(url)||strncmp(url,"https://",8))goto failed;
    esp_http_client_config_t http={
        .url=url,.cert_pem=(const char*)ca_pem_start,.timeout_ms=15000,.disable_auto_redirect=true,
        .username="display",.password=CONFIG_ZATCH_BROKER_PASSWORD,.auth_type=HTTP_AUTH_TYPE_BASIC
    };
    esp_https_ota_config_t cfg={.http_config=&http};
    err=esp_https_ota_begin(&cfg,&handle);
    if(err!=ESP_OK)goto failed;
    esp_app_desc_t incoming;
    err=esp_https_ota_get_img_desc(handle,&incoming);
    if(err!=ESP_OK)goto failed;
    const esp_app_desc_t *running=esp_app_get_description();
    log_app("Running firmware",running);
    log_app("Incoming firmware", &incoming);
    if(memcmp(incoming.project_name,running->project_name,sizeof(incoming.project_name))){
        err=ESP_ERR_INVALID_ARG;goto failed;
    }
    // A remote trigger authorizes only the exact locally published ELF identity.
    if(request.id[0]&&memcmp(incoming.app_elf_sha256,request.hash,sizeof(request.hash))){
        err=ESP_ERR_INVALID_VERSION;
        ESP_LOGE(TAG,"Published image does not match remote request");
        goto failed;
    }
    if(!memcmp(incoming.app_elf_sha256,running->app_elf_sha256,sizeof(incoming.app_elf_sha256))){
        esp_https_ota_abort(handle);atomic_store(&ota_state,OTA_CURRENT);
        ota_result(&request,"current","Requested firmware is already running");vTaskDelete(NULL);return;
    }
    atomic_store(&ota_state,OTA_DOWNLOADING);
    ota_result(&request,"downloading","Downloading the requested image");
    do {err=esp_https_ota_perform(handle);} while(err==ESP_ERR_HTTPS_OTA_IN_PROGRESS);
    if(err!=ESP_OK)goto failed;
    if(!esp_https_ota_is_complete_data_received(handle)){err=ESP_FAIL;goto failed;}
    atomic_store(&ota_state,OTA_VERIFYING);
    ota_result(&request,"verifying","Verifying image");
    err=esp_https_ota_finish(handle);handle=NULL; // finish always owns/frees the handle
    if(err!=ESP_OK)goto failed;
    log_app("OTA verified; rebooting into", &incoming);
    atomic_store(&ota_state,OTA_RESTARTING);
    ota_result(&request,"restarting","Image installed; awaiting verified boot");
    vTaskDelay(pdMS_TO_TICKS(800));
    esp_restart();
failed:
    if(handle)esp_https_ota_abort(handle);
    ESP_LOGE(TAG,"OTA failed: %s",esp_err_to_name(err));
    atomic_store(&ota_state,OTA_FAILED);
    ota_result(&request,"failed",esp_err_to_name(err));vTaskDelete(NULL);
}
bool ota_busy(void){
    int state=atomic_load(&ota_state);
    return state==OTA_CONNECTING||state==OTA_DOWNLOADING||state==OTA_VERIFYING||state==OTA_RESTARTING;
}
static bool start_ota_request(const ota_request_t *request){
    if(!atomic_load(&wifi_ready)||!clock_ok()||!atomic_load(&boot_verified)||!CONFIG_ZATCH_BROKER_HOST[0]||!CONFIG_ZATCH_BROKER_PASSWORD[0])return false;
    int state=atomic_load(&ota_state);
    if(state==OTA_CONNECTING||state==OTA_DOWNLOADING||state==OTA_VERIFYING||state==OTA_RESTARTING)return false;
    if(!atomic_compare_exchange_strong(&ota_state,&state,OTA_CONNECTING))return false;
    ota_request_t *copy=NULL;
    if(request){
        copy=malloc(sizeof(*copy));if(!copy){atomic_store(&ota_state,OTA_FAILED);return false;}
        *copy=*request;
        ota_result(request,"accepted","Connecting to configured update server");
    }
    if(xTaskCreate(ota_task,"ota",12288,copy,4,NULL)!=pdPASS){
        free(copy);atomic_store(&ota_state,OTA_FAILED);return false;
    }
    return true;
}
bool start_ota(void){return start_ota_request(NULL);}
static void handle_remote_ota(const cJSON *data){
    const cJSON *v=cJSON_GetObjectItemCaseSensitive(data,"v");
    const cJSON *id=cJSON_GetObjectItemCaseSensitive(data,"id");
    const cJSON *hash=cJSON_GetObjectItemCaseSensitive(data,"elf_sha256");
    const cJSON *expires=cJSON_GetObjectItemCaseSensitive(data,"expires");
    ota_request_t req;
    time_t now=time(NULL);
    if(!cJSON_IsNumber(v)||v->valuedouble!=1||!cJSON_IsString(id)||!cJSON_IsString(hash)||
       !cJSON_IsNumber(expires)||!ota_request_validate(id->valuestring,hash->valuestring,expires->valuedouble,now,&req))return;
    // QoS1 retransmissions must not trigger a second update or a spurious failure.
    static struct {char id[33];time_t expiry;} recent[8];
    int empty=-1;
    for(int i=0;i<8;i++){
        if(recent[i].expiry<now){if(empty<0)empty=i;continue;}
        if(!strcmp(recent[i].id,req.id))return;
    }
    if(empty<0){ota_result(&req,"failed","Too many recent requests");return;}
    strcpy(recent[empty].id,req.id);recent[empty].expiry=now+60;
    if(!start_ota_request(&req))ota_result(&req,"failed","Updater busy or device not ready");
}
#if CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE
static bool pending_verification(void){
    esp_ota_img_states_t state;
    return esp_ota_get_state_partition(esp_ota_get_running_partition(),&state)==ESP_OK
        && state==ESP_OTA_IMG_PENDING_VERIFY;
}
#endif
void app_main(void){
    log_app("Booted firmware",esp_app_get_description());
    const esp_partition_t *running_slot=esp_ota_get_running_partition();
    ESP_LOGI(TAG,"Running slot: %s",running_slot?running_slot->label:"unknown");
    esp_err_t r=nvs_flash_init();
    if(r==ESP_ERR_NVS_NO_FREE_PAGES||r==ESP_ERR_NVS_NEW_VERSION_FOUND){ESP_ERROR_CHECK(nvs_flash_erase());r=nvs_flash_init();}
    ESP_ERROR_CHECK(r);
    inbox=xQueueCreate(24,sizeof(event_t));configASSERT(inbox);
    ESP_ERROR_CHECK(board_init());dashboard_init();
#if CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE
    bool verify=pending_verification();
    atomic_store(&boot_verified,!verify);
    if(verify)ESP_LOGI(TAG,"OTA boot pending verification; waiting for authenticated MQTT");
    int64_t verification_deadline=esp_timer_get_time()+120000000;
#else
    atomic_store(&boot_verified,true);
#endif
    xTaskCreate(network,"network",6144,NULL,5,NULL);
    int64_t next_device_status=0;
    while(1){
        event_t e;
        for(int count=0;count<6&&xQueueReceive(inbox,&e,0)==pdTRUE;count++){
            cJSON *data=cJSON_Parse(e.body);free(e.body);
            if(data){
                if(!strcmp(e.host,"device"))handle_remote_ota(data);
                else dashboard_update(e.host,e.kind,data);
                cJSON_Delete(data);
            }
        }
        dashboard_tick(atomic_load(&online),clock_ok());
#if CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE
        // Confirm only after the board/UI initialize and authenticated MQTT reconnects.
        if(verify&&atomic_load(&online)){
            if(esp_ota_mark_app_valid_cancel_rollback()==ESP_OK){
                verify=false;atomic_store(&boot_verified,true);next_device_status=0;ESP_LOGI(TAG,"OTA boot verified");
            }
        }
        if(verify&&esp_timer_get_time()>=verification_deadline){
            ESP_LOGE(TAG,"New firmware could not reconnect; rolling back");
            esp_err_t rollback=esp_ota_mark_app_invalid_rollback_and_reboot();
            // If no valid previous image exists, keep the UI alive rather than reboot-loop.
            ESP_LOGE(TAG,"Rollback unavailable: %s",esp_err_to_name(rollback));verify=false;
        }
#endif
        // A retained, timestamped heartbeat lets the Windows companion verify the
        // actual running image after reboot (including rollback or lost ACKs).
        int64_t now=esp_timer_get_time();
        if(!atomic_load(&online))next_device_status=0;
        else if(now>=next_device_status){
            publish_device_status();next_device_status=now+5000000;
        }
        uint32_t wait=lv_timer_handler();if(wait>12)wait=12;if(wait<3)wait=3;
        vTaskDelay(pdMS_TO_TICKS(wait));
    }
}
