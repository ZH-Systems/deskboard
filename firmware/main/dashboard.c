#include "dashboard.h"
#include "board.h"
#include "lvgl.h"
#include "esp_timer.h"
#include "esp_app_desc.h"
#include "sdkconfig.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <stdint.h>

#define MAX_NOTICES 30
#define MAX_ACTIONS 20
#define MAX_SERVICES 32
#define BG 0x10151f
#define PANEL 0x1b2534
#define TEXT 0xe5edf7
#define MUTED 0x9baec3
#define BLUE 0x62c7ed
#define GREEN 0x69dca4
#define AMBER 0xffc66b
#if LV_FONT_MONTSERRAT_24
#define F24 &lv_font_montserrat_24
#else
#define F24 LV_FONT_DEFAULT
#endif
#if LV_FONT_MONTSERRAT_20
#define F20 &lv_font_montserrat_20
#else
#define F20 LV_FONT_DEFAULT
#endif
#if LV_FONT_MONTSERRAT_16
#define F16 &lv_font_montserrat_16
#else
#define F16 LV_FONT_DEFAULT
#endif

typedef struct {char id[97],label[64];int host;bool confirm;} action_t;
typedef struct {char id[65],app[48],title[128],body[384];time_t ts;bool unread;} notice_t;
typedef struct {char id[64],name[64],state[24];} service_t;
typedef struct {bool online,metrics;time_t ts;double cpu,ram,disk,gpu,temp,rx,tx;action_t actions[MAX_ACTIONS];int count;} host_t;
static host_t hosts[2];
static notice_t notices[MAX_NOTICES];static int notice_count;
static service_t services[MAX_SERVICES];static int service_count;
static const char *host_ids[]={"windows","linux"};
static const char *host_names[]={"Workstation","Linux server"};
static const char *tabs[]={"Overview","Inbox","Actions","Services","Settings"};
static lv_obj_t *body,*header_status,*clock_label,*footer,*nav[5],*dialog,*sleep_cover,*detail_overlay,*toast;
static int page=0,rendered_page=-1;
static bool private_mode=true,dnd=false,connected=false,clock_ready=false,dirty=true;
static char pending[32],message[192]="Waiting for broker";
static int64_t pending_since=0,toast_until=0;
static bool auto_sleep=false;
static action_t selected;
static time_t last_refresh;
static unsigned unread(void){unsigned n=0;for(int i=0;i<notice_count;i++)if(notices[i].unread)n++;return n;}
static void text_changed(lv_obj_t *o,const char *s){if(strcmp(lv_label_get_text(o),s))lv_label_set_text(o,s);}
static const cJSON *field(const cJSON *d,const char *k){return cJSON_GetObjectItemCaseSensitive(d,k);}
static double num(const cJSON *d,const char *k){const cJSON *x=field(d,k);return cJSON_IsNumber(x)?x->valuedouble:-1;}
static bool boolean(const cJSON *d,const char *k){return cJSON_IsTrue(field(d,k));}
static void str(char *out,size_t n,const cJSON *d,const char *k){const cJSON *x=field(d,k);snprintf(out,n,"%s",cJSON_IsString(x)&&x->valuestring?x->valuestring:"");}
static lv_obj_t *label(lv_obj_t *parent,const char *s,int x,int y,int w,const lv_font_t *font,uint32_t color){
    lv_obj_t *o=lv_label_create(parent);lv_label_set_text(o,s);lv_obj_set_pos(o,x,y);
    if(w>0){lv_obj_set_width(o,w);lv_label_set_long_mode(o,LV_LABEL_LONG_WRAP);}
    lv_obj_set_style_text_font(o,font,0);lv_obj_set_style_text_color(o,lv_color_hex(color),0);return o;
}
static lv_obj_t *panel(lv_obj_t *parent,int x,int y,int w,int h){
    lv_obj_t *o=lv_obj_create(parent);lv_obj_set_pos(o,x,y);lv_obj_set_size(o,w,h);
    lv_obj_set_style_bg_color(o,lv_color_hex(PANEL),0);lv_obj_set_style_bg_opa(o,LV_OPA_COVER,0);
    lv_obj_set_style_border_width(o,0,0);lv_obj_set_style_radius(o,12,0);lv_obj_set_style_pad_all(o,0,0);
    lv_obj_clear_flag(o,LV_OBJ_FLAG_SCROLLABLE);return o;
}
static lv_obj_t *button(lv_obj_t *parent,const char *s,int x,int y,int w,int h,lv_event_cb_t cb,void *arg){
    lv_obj_t *o=lv_btn_create(parent);lv_obj_set_pos(o,x,y);lv_obj_set_size(o,w,h);
    lv_obj_set_style_bg_color(o,lv_color_hex(0x293b50),0);lv_obj_set_style_radius(o,9,0);lv_obj_set_style_shadow_width(o,0,0);
    lv_obj_t *l=lv_label_create(o);lv_label_set_text(l,s);lv_obj_set_width(l,w-12);lv_label_set_long_mode(l,LV_LABEL_LONG_DOT);
    lv_obj_set_style_text_align(l,LV_TEXT_ALIGN_CENTER,0);lv_obj_set_style_text_font(l,F16,0);lv_obj_set_style_text_color(l,lv_color_hex(TEXT),0);lv_obj_center(l);
    if(cb) {
        lv_obj_add_event_cb(o,cb,LV_EVENT_CLICKED,arg);
    }
    return o;
}
static bool fresh(int host){return connected&&hosts[host].online&&hosts[host].metrics&&clock_ready&&time(NULL)-hosts[host].ts<25&&time(NULL)-hosts[host].ts>=-10;}
static bool eligible(int host){return fresh(host);}
static void pct(lv_obj_t *p,const char *title,double v,int x,int y){
    char s[40];snprintf(s,sizeof(s),v<0?"%s --":"%s %.0f%%",title,v);
    label(p,s,x,y,164,F16,TEXT);
    lv_obj_t *bar=lv_bar_create(p);lv_obj_set_pos(bar,x,y+27);lv_obj_set_size(bar,158,7);
    lv_obj_set_style_bg_color(bar,lv_color_hex(0x34465e),0);
    lv_obj_set_style_bg_color(bar,lv_color_hex(v>90?AMBER:BLUE),LV_PART_INDICATOR);
    lv_bar_set_value(bar,v<0?0:(v>100?100:(int)v),LV_ANIM_OFF);
}
static void overview(void){
    for(int i=0;i<2;i++){
        host_t *h=&hosts[i];
        lv_obj_t *p=panel(body,8+i*384,8,372,220);
        label(p,host_names[i],14,12,244,F24,TEXT);
        label(p,fresh(i)?"LIVE":(connected&&h->online?"STALE":"OFFLINE"),270,17,96,F16,fresh(i)?GREEN:AMBER);
        bool f=fresh(i);
        pct(p,"CPU",f?h->cpu:-1,14,60);pct(p,"RAM",f?h->ram:-1,198,60);
        pct(p,"Disk",f?h->disk:-1,14,110);pct(p,"GPU",f?h->gpu:-1,198,110);
        char line[110];
        if(f)snprintf(line,sizeof(line),"RX %.1f MB/s  TX %.1f MB/s",h->rx/1e6,h->tx/1e6);else strcpy(line,"Waiting for fresh metrics");
        label(p,line,14,170,350,F16,MUTED);
        if(f&&h->temp>=0){snprintf(line,sizeof(line),"Temperature %.1f C",h->temp);label(p,line,14,196,350,F16,MUTED);}
    }
    lv_obj_t *p=panel(body,8,240,756,106);char s[72];
    snprintf(s,sizeof(s),"%u unread notifications",unread());label(p,s,14,12,728,F20,TEXT);
    if(notice_count)snprintf(s,sizeof(s),"Latest: %s",notices[0].app);else strcpy(s,"No notifications received");
    label(p,s,14,47,728,F16,MUTED);
    if(notice_count&&!private_mode)label(p,notices[0].title,14,70,728,F16,TEXT);
}
static void mark_all(lv_event_t *e){(void)e;for(int i=0;i<notice_count;i++)notices[i].unread=false;dirty=true;}
static void clear_all(lv_event_t *e){(void)e;memset(notices,0,sizeof(notices));notice_count=0;dirty=true;}
static void close_detail(lv_event_t *e){
    (void)e; if(detail_overlay){lv_obj_del(detail_overlay);detail_overlay=NULL;}dirty=true;
}
static void open_detail(lv_event_t *e){
    int index=(int)(intptr_t)lv_event_get_user_data(e);
    if(index<0||index>=notice_count||detail_overlay)return;
    notice_t *n=&notices[index];n->unread=false;
    detail_overlay=panel(lv_scr_act(),18,18,764,444);
    lv_obj_set_style_border_width(detail_overlay,1,0);lv_obj_set_style_border_color(detail_overlay,lv_color_hex(0x43556b),0);
    label(detail_overlay,n->app,22,18,590,F24,BLUE);
    button(detail_overlay,"Close",620,10,122,44,close_detail,NULL);
    lv_obj_t *scroll=lv_obj_create(detail_overlay);lv_obj_set_pos(scroll,20,69);lv_obj_set_size(scroll,724,353);
    lv_obj_set_style_bg_opa(scroll,LV_OPA_TRANSP,0);lv_obj_set_style_border_width(scroll,0,0);lv_obj_set_style_pad_all(scroll,0,0);
    lv_obj_set_scroll_dir(scroll,LV_DIR_VER);
    lv_obj_t *title=label(scroll,n->title,2,8,706,F24,TEXT);lv_obj_update_layout(title);
    label(scroll,n->body[0]?n->body:"No message body was forwarded.",2,lv_obj_get_height(title)+28,706,F20,MUTED);
}
static void inbox_page(void){
    char s[80];snprintf(s,sizeof(s),"%u unread / %d stored locally",unread(),notice_count);
    label(body,s,10,12,320,F20,TEXT);
    button(body,"Mark all read",440,3,152,42,mark_all,NULL);button(body,"Clear inbox",606,3,152,42,clear_all,NULL);
    if(!notice_count){label(body,"No notifications received yet.",14,68,720,F20,MUTED);return;}
    for(int i=0;i<notice_count;i++){
        notice_t *n=&notices[i];lv_obj_t *p=panel(body,8,55+i*100,756,92);
        lv_obj_add_flag(p,LV_OBJ_FLAG_CLICKABLE);lv_obj_add_event_cb(p,open_detail,LV_EVENT_CLICKED,(void*)(intptr_t)i);
        snprintf(s,sizeof(s),"%s%s",n->unread?"NEW  ":"",n->app);
        label(p,s,12,8,580,F16,n->unread?BLUE:MUTED);
        if(n->ts>0){struct tm t;localtime_r(&n->ts,&t);strftime(s,sizeof(s),"%H:%M",&t);label(p,s,675,8,75,F16,MUTED);}
        lv_obj_t *title=label(p,private_mode?"Tap to view notification":n->title,12,32,730,F20,TEXT);lv_obj_set_height(title,25);lv_label_set_long_mode(title,LV_LABEL_LONG_DOT);
        if(!private_mode){lv_obj_t *l=label(p,n->body,12,62,730,F16,MUTED);lv_obj_set_height(l,20);lv_label_set_long_mode(l,LV_LABEL_LONG_DOT);}
    }
}
static void run_selected(void){
    if(pending[0]){strcpy(message,"Another action is still pending");return;}
    if(send_command(host_ids[selected.host],selected.id,pending,sizeof(pending))){
        snprintf(message,sizeof(message),"Sent: %s",selected.label);pending_since=esp_timer_get_time();
    }else strcpy(message,"Cannot send: broker or clock unavailable");
}
static void confirm(lv_event_t *e){
    const char *btn=lv_msgbox_get_active_btn_text(lv_event_get_current_target(e));
    if(btn&&strcmp(btn,"Run")==0)run_selected();
    if(btn){lv_msgbox_close(dialog);dialog=NULL;}
}
static void action_click(lv_event_t *e){
    action_t *a=lv_event_get_user_data(e);
    if(!eligible(a->host)){strcpy(message,"Target is offline");return;}
    if(dialog||pending[0])return;
    selected=*a;
    if(!a->confirm){run_selected();return;}
    static const char *choices[]={"Cancel","Run",""};
    dialog=lv_msgbox_create(NULL,"Confirm action",a->label,choices,false);
    lv_obj_set_width(dialog,400);lv_obj_center(dialog);
    lv_obj_add_event_cb(dialog,confirm,LV_EVENT_VALUE_CHANGED,NULL);
}
static void actions_page(void){
    int y=5;
    for(int h=0;h<2;h++){
        char heading[80];snprintf(heading,sizeof(heading),"%s  /  %s",host_names[h],eligible(h)?"online":"offline");
        label(body,heading,10,y+5,720,F20,TEXT);y+=40;
        if(!hosts[h].count){label(body,"No configured actions",10,y,720,F16,MUTED);y+=34;continue;}
        for(int i=0;i<hosts[h].count;i++){
            action_t *a=&hosts[h].actions[i];
            lv_obj_t *b=button(body,a->label,8+(i%3)*252,y+(i/3)*68,238,56,action_click,a);
            if(!eligible(h))lv_obj_add_state(b,LV_STATE_DISABLED);
        }
        y+=((hosts[h].count+2)/3)*68+16;
    }
}
static void services_page(void){
    label(body,"Linux services",10,12,740,F24,TEXT);
    if(!eligible(1)){label(body,"Linux agent offline. Last-known status may be stale.",10,48,740,F16,AMBER);}
    else if(!service_count){label(body,"No container data. Enable Docker monitoring in the Linux configuration.",10,48,740,F16,MUTED);}
    for(int i=0;i<service_count;i++){
        service_t *s=&services[i];lv_obj_t *p=panel(body,8,79+i*60,756,52);
        label(p,s->name,12,16,500,F20,TEXT);label(p,s->state,560,18,180,F16,(!strcmp(s->state,"running")||!strcmp(s->state,"up"))?GREEN:AMBER);
    }
}
static void privacy(lv_event_t *e){(void)e;private_mode=!private_mode;if(toast){lv_obj_del(toast);toast=NULL;}dirty=true;}
static void toggle_dnd(lv_event_t *e){(void)e;dnd=!dnd;if(dnd&&toast){lv_obj_del(toast);toast=NULL;}dirty=true;}
static void wake(lv_event_t *e){(void)e;board_backlight(true);if(sleep_cover){lv_obj_del(sleep_cover);sleep_cover=NULL;}auto_sleep=false;}
static void sleep_now(lv_event_t *e){(void)e;if(sleep_cover)return;if(toast){lv_obj_del(toast);toast=NULL;}sleep_cover=lv_btn_create(lv_scr_act());lv_obj_set_size(sleep_cover,800,480);lv_obj_set_pos(sleep_cover,0,0);lv_obj_set_style_bg_color(sleep_cover,lv_color_hex(0),0);lv_obj_add_event_cb(sleep_cover,wake,LV_EVENT_CLICKED,NULL);board_backlight(false);}
static void ota_confirm(lv_event_t *e){const char *b=lv_msgbox_get_active_btn_text(lv_event_get_current_target(e));if(!b)return;if(!strcmp(b,"Update")){strcpy(message,start_ota()?"OTA started; keep power connected":"OTA unavailable or already running");dirty=true;}lv_msgbox_close(dialog);dialog=NULL;}
static void ota(lv_event_t *e){(void)e;if(dialog)return;static const char *choices[]={"Cancel","Update",""};dialog=lv_msgbox_create(NULL,"Firmware update","Install the approved firmware from your local update server?",choices,false);lv_obj_center(dialog);lv_obj_add_event_cb(dialog,ota_confirm,LV_EVENT_VALUE_CHANGED,NULL);}
static void settings_page(void){
    label(body,"Privacy & display",10,12,740,F24,TEXT);
    button(body,private_mode?"Privacy: ON":"Privacy: OFF",8,55,360,60,privacy,NULL);
    button(body,dnd?"Meeting mode: ON":"Meeting mode: OFF",390,55,360,60,toggle_dnd,NULL);
    label(body,"Privacy hides message text. Meeting mode suppresses new message banners.",10,130,745,F16,MUTED);
    button(body,"Turn screen off",8,185,360,60,sleep_now,NULL);
    button(body,"Install firmware update",390,185,360,60,ota,NULL);
    char version[80];snprintf(version,sizeof(version),"Firmware: %.31s",esp_app_get_description()->version);
    label(body,version,10,254,740,F16,TEXT);
    label(body,ota_status(),10,282,740,F16,MUTED);
    label(body,"Restart clears the inbox. Tap anywhere to wake the display.",10,322,740,F16,MUTED);
}
static void render(void){
    if(dialog||sleep_cover||detail_overlay)return;
    int scroll=page==rendered_page?lv_obj_get_scroll_y(body):0;dirty=false;lv_obj_clean(body);
    for(int i=0;i<5;i++)lv_obj_set_style_bg_color(nav[i],lv_color_hex(i==page?0x255e77:0x202d3e),0);
    if(page==0)overview();else if(page==1)inbox_page();else if(page==2)actions_page();else if(page==3)services_page();else settings_page();
    lv_obj_update_layout(body);lv_obj_scroll_to_y(body,scroll,LV_ANIM_OFF);rendered_page=page;
}
static void dismiss_toast(void){if(toast){lv_obj_del(toast);toast=NULL;}}
static void toast_click(lv_event_t *e){(void)e;dismiss_toast();page=1;dirty=true;}
static void show_toast(const notice_t *n){
    if(dnd||dialog||sleep_cover||detail_overlay)return;
    dismiss_toast();toast=panel(lv_scr_act(),15,321,770,83);
    lv_obj_set_style_bg_color(toast,lv_color_hex(0x29435b),0);
    lv_obj_set_style_border_width(toast,1,0);lv_obj_set_style_border_color(toast,lv_color_hex(BLUE),0);
    label(toast,n->app,14,10,730,F20,BLUE);
    lv_obj_t *l=label(toast,private_mode?"New notification. Tap to open inbox.":n->title,14,43,730,F16,TEXT);
    lv_obj_set_height(l,22);lv_label_set_long_mode(l,LV_LABEL_LONG_DOT);
    lv_obj_add_flag(toast,LV_OBJ_FLAG_CLICKABLE);lv_obj_add_event_cb(toast,toast_click,LV_EVENT_CLICKED,NULL);
    toast_until=esp_timer_get_time()+5000000;
}
static void navigate(lv_event_t *e){dismiss_toast();page=(int)(intptr_t)lv_event_get_user_data(e);dirty=true;}
void dashboard_init(void){
    lv_obj_t *root=lv_scr_act();lv_obj_set_style_bg_color(root,lv_color_hex(BG),0);lv_obj_clear_flag(root,LV_OBJ_FLAG_SCROLLABLE);
    label(root,"ZATCH / COMMAND CENTRE",16,12,480,F24,TEXT);
    header_status=label(root,"OFFLINE",520,15,140,F16,AMBER);
    clock_label=label(root,"--:--",686,12,110,F20,TEXT);
    body=lv_obj_create(root);lv_obj_set_pos(body,12,55);lv_obj_set_size(body,776,354);
    lv_obj_set_style_bg_opa(body,LV_OPA_TRANSP,0);lv_obj_set_style_border_width(body,0,0);lv_obj_set_style_pad_all(body,0,0);
    lv_obj_set_scroll_dir(body,LV_DIR_VER);lv_obj_set_scrollbar_mode(body,LV_SCROLLBAR_MODE_AUTO);
    footer=label(root,message,16,411,768,F16,MUTED);lv_label_set_long_mode(footer,LV_LABEL_LONG_DOT);
    for(int i=0;i<5;i++)nav[i]=button(root,tabs[i],12+i*156,438,150,38,navigate,(void*)(intptr_t)i);
    render();
}
void dashboard_update(const char *host,const char *kind,const cJSON *data){
    if(num(data,"v")!=1)return;
    int h=!strcmp(host,"linux");host_t *m=&hosts[h];
    if(!strcmp(kind,"status")){m->online=boolean(data,"online");dirty=true;}
    else if(!strcmp(kind,"metrics")){
        m->ts=(time_t)num(data,"ts");m->metrics=true;m->cpu=num(data,"cpu");m->ram=num(data,"ram");m->disk=num(data,"disk");m->gpu=num(data,"gpu");m->temp=num(data,"temperature");m->rx=num(data,"rx_bps");m->tx=num(data,"tx_bps");
        if(page==0||page==2||page==3)dirty=true;
    }else if(!strcmp(kind,"actions")){
        m->count=0;const cJSON *item; cJSON_ArrayForEach(item,field(data,"items")){
            if(m->count>=MAX_ACTIONS)break;
            action_t *a=&m->actions[m->count];str(a->id,sizeof(a->id),item,"id");str(a->label,sizeof(a->label),item,"label");a->confirm=boolean(item,"confirm");a->host=h;
            if(a->id[0]&&a->label[0])m->count++;
        }if(page==2)dirty=true;
    }else if(!strcmp(kind,"services")&&h==1){
        service_count=0;const cJSON *item;cJSON_ArrayForEach(item,field(data,"items")){
            if(service_count>=MAX_SERVICES)break;
            service_t *s=&services[service_count++];str(s->id,sizeof(s->id),item,"id");str(s->name,sizeof(s->name),item,"name");str(s->state,sizeof(s->state),item,"state");
        }if(page==3)dirty=true;
    }else if(!strcmp(kind,"notifications")){
        notice_t n={0};str(n.id,sizeof(n.id),data,"id");str(n.app,sizeof(n.app),data,"app");str(n.title,sizeof(n.title),data,"title");str(n.body,sizeof(n.body),data,"body");
        if(!n.id[0]||!n.app[0])return;
        for(int i=0;i<notice_count;i++)if(!strcmp(notices[i].id,n.id))return;
        n.ts=(time_t)num(data,"ts");n.unread=true;
        if(notice_count<MAX_NOTICES)notice_count++;
        memmove(notices+1,notices,(notice_count-1)*sizeof(notice_t));notices[0]=n;
        if(!dnd){snprintf(message,sizeof(message),"New notification: %s",n.app);show_toast(&n);}
        if(page==0||page==1)dirty=true;
    }else if(!strcmp(kind,"results")){
        char id[32];str(id,sizeof(id),data,"id");
        if(pending[0]&&!strcmp(id,pending)){char result[128];str(result,sizeof(result),data,"message");snprintf(message,sizeof(message),"%s: %s",boolean(data,"ok")?"Success":"Failed",result);pending[0]=0;}
    }
}
void dashboard_tick(bool broker,bool sync){
    if(connected!=broker){connected=broker;if(!broker){hosts[0].online=false;hosts[1].online=false;}snprintf(message,sizeof(message),"%s",broker?"Broker connected":"Broker disconnected");dirty=true;}
    clock_ready=sync;
    if(toast&&esp_timer_get_time()>toast_until)dismiss_toast();
#if CONFIG_ZATCH_NIGHT_SLEEP
    if(sync){
        time_t now=time(NULL);struct tm t;localtime_r(&now,&t);
        int start=CONFIG_ZATCH_SLEEP_START,end=CONFIG_ZATCH_SLEEP_END;
        bool night=start>end?(t.tm_hour>=start||t.tm_hour<end):(t.tm_hour>=start&&t.tm_hour<end);
        if(!night&&auto_sleep&&sleep_cover)wake(NULL);
        if(night&&!sleep_cover&&!dialog&&!detail_overlay&&lv_disp_get_inactive_time(lv_disp_get_default())>(uint32_t)CONFIG_ZATCH_SLEEP_IDLE*60000){dismiss_toast();sleep_now(NULL);auto_sleep=true;}
    }
#endif
    if(pending[0]&&esp_timer_get_time()-pending_since>40000000){pending[0]=0;strcpy(message,"Action result timed out; check target before retrying");}
    char s[64];snprintf(s,sizeof(s),"%s",broker?"CONNECTED":(sync?"OFFLINE":"SYNCING"));
    text_changed(header_status,s);
    lv_obj_set_style_text_color(header_status,lv_color_hex(broker?GREEN:AMBER),0);
    if(sync){time_t now=time(NULL);struct tm t;localtime_r(&now,&t);strftime(s,sizeof(s),"%H:%M",&t);text_changed(clock_label,s);if(page==0&&now-last_refresh>=10){last_refresh=now;dirty=true;}}
    const char *ota=ota_status();
    static const char *last_ota;
    if(ota!=last_ota){
        if(last_ota)snprintf(message,sizeof(message),"%s",ota);
        last_ota=ota;
        if(page==4)dirty=true;
    }
    text_changed(footer,message);
    char inbox_text[40];snprintf(inbox_text,sizeof(inbox_text),"Inbox (%u)",unread());text_changed(lv_obj_get_child(nav[1],0),inbox_text);
    if(dirty)render();
}
