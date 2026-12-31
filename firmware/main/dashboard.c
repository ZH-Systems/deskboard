#include "dashboard.h"
#include "board.h"
#include "desk_clock.h"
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
#define BG 0x0c1420
#define PANEL 0x162333
#define BORDER 0x2b3e50
#define TEXT 0xf0f6fc
#define MUTED 0x90a6b9
#define BLUE 0x5ad5f3
#define GREEN 0x62e5b2
#define AMBER 0xffc66b
#define CLOCK_IDLE_MS 60000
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
static lv_obj_t *body,*header_status,*clock_label,*footer,*nav[5],*dialog,*sleep_cover,*detail_overlay,*toast,*idle_cover;
static lv_obj_t *idle_hint;
static bool idle_visible=false;
static bool data_dirty=false,overview_dirty=true;
static bool last_fresh[2];
static time_t last_second;
static bool clock_needs_refresh=true;
typedef struct {
    lv_obj_t *status,*value[4],*bar[4],*network,*temperature;
    int last_state;
    bool high[4];
} overview_view_t;
static overview_view_t overview_views[2];
static lv_obj_t *overview_unread,*overview_latest,*overview_preview;
typedef struct {
    lv_obj_t *segments[4][7],*ampm,*zone,*date;
    int masks[4];
    uint32_t color;
} world_clock_view_t;
static world_clock_view_t world_views[DESK_CLOCK_COUNT];
static action_t rendered_actions[2][MAX_ACTIONS];
static char rendered_notice_ids[MAX_NOTICES][65];
static char docker_monitoring[16];
static void show_idle(void);
static void leave_idle(void);
static int page=0,rendered_page=-1;
static bool private_mode=true,dnd=false,connected=false,clock_ready=false,dirty=true;
static char pending[32],message[192]="Waiting for broker";
static int64_t pending_since=0,toast_until=0;
static bool auto_sleep=false;
static action_t selected;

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
    lv_obj_set_style_border_width(o,1,0);lv_obj_set_style_border_color(o,lv_color_hex(BORDER),0);lv_obj_set_style_radius(o,14,0);lv_obj_set_style_pad_all(o,0,0);
    lv_obj_clear_flag(o,LV_OBJ_FLAG_SCROLLABLE);return o;
}
static lv_obj_t *button(lv_obj_t *parent,const char *s,int x,int y,int w,int h,lv_event_cb_t cb,void *arg){
    lv_obj_t *o=lv_btn_create(parent);lv_obj_set_pos(o,x,y);lv_obj_set_size(o,w,h);
    lv_obj_set_style_bg_color(o,lv_color_hex(0x25384b),0);
    lv_obj_set_style_bg_color(o,lv_color_hex(0x35758e),LV_STATE_PRESSED);
    lv_obj_set_style_bg_color(o,lv_color_hex(0x192635),LV_STATE_DISABLED);
    lv_obj_set_style_radius(o,10,0);lv_obj_set_style_shadow_width(o,0,0);
    lv_obj_set_style_border_width(o,1,0);lv_obj_set_style_border_color(o,lv_color_hex(BORDER),0);
    lv_obj_t *l=lv_label_create(o);lv_label_set_text(l,s);lv_obj_set_width(l,w-12);lv_label_set_long_mode(l,LV_LABEL_LONG_DOT);
    lv_obj_set_style_text_align(l,LV_TEXT_ALIGN_CENTER,0);lv_obj_set_style_text_font(l,F16,0);lv_obj_set_style_text_color(l,lv_color_hex(TEXT),0);lv_obj_center(l);
    if(cb) {
        lv_obj_add_event_cb(o,cb,LV_EVENT_CLICKED,arg);
    }
    return o;
}
static bool fresh(int host){return connected&&hosts[host].online&&hosts[host].metrics&&clock_ready&&time(NULL)-hosts[host].ts<25&&time(NULL)-hosts[host].ts>=-10;}
static bool eligible(int host){return fresh(host);}
static void build_metric(overview_view_t *view, lv_obj_t *p,int index,const char *title,int x,int y){
    label(p,title,x,y,164,F16,MUTED);
    view->value[index]=label(p,"--",x,y+19,164,F20,TEXT);
    lv_obj_t *bar=lv_bar_create(p);view->bar[index]=bar;
    lv_obj_set_pos(bar,x,y+46);lv_obj_set_size(bar,158,6);
    lv_obj_set_style_bg_color(bar,lv_color_hex(0x31445a),0);
    lv_obj_set_style_bg_color(bar,lv_color_hex(BLUE),LV_PART_INDICATOR);
    lv_bar_set_value(bar,0,LV_ANIM_OFF);view->high[index]=false;
}
static void overview_refresh(void){
    if(rendered_page!=0||page!=0||idle_visible||sleep_cover||dialog||detail_overlay)return;
    for(int i=0;i<2;i++){
        host_t *h=&hosts[i];overview_view_t *view=&overview_views[i];
        bool live=fresh(i);int status=live?2:connected&&h->online?1:0;
        if(view->last_state!=status){
            text_changed(view->status,status==2?"LIVE":status==1?"STALE":"OFFLINE");
            lv_obj_set_style_text_color(view->status,lv_color_hex(status==2?GREEN:AMBER),0);
            view->last_state=status;
        }
        double values[]={h->cpu,h->ram,h->disk,h->gpu};
        for(int j=0;j<4;j++){
            double v=live?values[j]:-1;
            char line[32];
            if(v<0)snprintf(line,sizeof(line),"--");else snprintf(line,sizeof(line),"%.0f%%",v);
            text_changed(view->value[j],line);
            int percent=v<0?0:v>100?100:(int)v;
            if(lv_bar_get_value(view->bar[j])!=percent)lv_bar_set_value(view->bar[j],percent,LV_ANIM_OFF);
            bool high=v>90;
            if(high!=view->high[j]){
                lv_obj_set_style_bg_color(view->bar[j],lv_color_hex(high?AMBER:BLUE),LV_PART_INDICATOR);
                view->high[j]=high;
            }
        }
        char line[96];
        if(live)snprintf(line,sizeof(line),"RX %.1f MB/s   TX %.1f MB/s",h->rx/1e6,h->tx/1e6);
        else snprintf(line,sizeof(line),"Waiting for fresh metrics");
        text_changed(view->network,line);
        if(live&&h->temp>=0)snprintf(line,sizeof(line),"Temperature %.1f C",h->temp);
        else snprintf(line,sizeof(line),"%s",live?"Temperature unavailable":"");
        text_changed(view->temperature,line);
    }
    char line[96];snprintf(line,sizeof(line),"%u unread notifications",unread());
    text_changed(overview_unread,line);
    if(notice_count)snprintf(line,sizeof(line),"Latest: %s",notices[0].app);
    else snprintf(line,sizeof(line),"No notifications received");
    text_changed(overview_latest,line);
    text_changed(overview_preview,notice_count&&!private_mode?notices[0].title:"");
    overview_dirty=false;
}
static void overview(void){
    memset(overview_views,0,sizeof(overview_views));
    for(int i=0;i<2;i++){
        overview_view_t *view=&overview_views[i];view->last_state=-1;
        lv_obj_t *p=panel(body,8+i*384,8,372,234);
        label(p,host_names[i],14,12,254,F24,TEXT);
        view->status=label(p,"OFFLINE",270,17,96,F16,AMBER);
        build_metric(view,p,0,"CPU",14,54);build_metric(view,p,1,"RAM",198,54);
        build_metric(view,p,2,"Disk",14,116);build_metric(view,p,3,"GPU",198,116);
        view->network=label(p,"",14,180,344,F16,MUTED);
        view->temperature=label(p,"",14,204,344,F16,MUTED);
    }
    lv_obj_t *p=panel(body,8,251,756,95);
    overview_unread=label(p,"",14,9,728,F20,TEXT);
    overview_latest=label(p,"",14,39,728,F16,MUTED);
    overview_preview=label(p,"",14,63,728,F16,TEXT);
    lv_label_set_long_mode(overview_preview,LV_LABEL_LONG_DOT);
    overview_dirty=true;
}
static void mark_all(lv_event_t *e){(void)e;for(int i=0;i<notice_count;i++)notices[i].unread=false;dirty=true;clock_needs_refresh=true;}
static void clear_all(lv_event_t *e){(void)e;memset(notices,0,sizeof(notices));notice_count=0;dirty=true;clock_needs_refresh=true;}
static void close_detail(lv_event_t *e){
    (void)e; if(detail_overlay){lv_obj_del(detail_overlay);detail_overlay=NULL;}dirty=true;
}
static void open_detail(lv_event_t *e){
    const char *id=lv_event_get_user_data(e);
    if(!id||detail_overlay)return;
    notice_t *n=NULL;
    for(int i=0;i<notice_count;i++)if(!strcmp(notices[i].id,id)){n=&notices[i];break;}
    if(!n){data_dirty=true;return;}
    n->unread=false;data_dirty=true;overview_dirty=true;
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
        snprintf(rendered_notice_ids[i],sizeof(rendered_notice_ids[i]),"%s",n->id);
        lv_obj_add_flag(p,LV_OBJ_FLAG_CLICKABLE);lv_obj_add_event_cb(p,open_detail,LV_EVENT_CLICKED,rendered_notice_ids[i]);
        snprintf(s,sizeof(s),"%s%s",n->unread?"NEW  ":"",n->app);
        label(p,s,12,8,585,F16,n->unread?BLUE:MUTED);
        if(n->ts>0){struct tm t;localtime_r(&n->ts,&t);desk_clock_format_12(&t,s,sizeof(s));
            lv_obj_t *timestamp=label(p,s,606,8,136,F16,MUTED);
            lv_obj_set_style_text_align(timestamp,LV_TEXT_ALIGN_RIGHT,0);}
        lv_obj_t *title=label(p,private_mode?"Tap to view notification":n->title,12,32,730,F20,TEXT);lv_obj_set_height(title,25);lv_label_set_long_mode(title,LV_LABEL_LONG_DOT);
        if(!private_mode){lv_obj_t *l=label(p,n->body,12,62,730,F16,MUTED);lv_obj_set_height(l,20);lv_label_set_long_mode(l,LV_LABEL_LONG_DOT);}
    }
}
static void run_selected(void){
    if(pending[0]){strcpy(message,"Another action is still pending");return;}
    if(!eligible(selected.host)){strcpy(message,"Target is offline");return;}
    // Reject a button/confirmation whose retained action definition changed.
    bool still_allowed=false;
    for(int i=0;i<hosts[selected.host].count;i++){
        action_t *a=&hosts[selected.host].actions[i];
        if(!strcmp(a->id,selected.id)&&!strcmp(a->label,selected.label)&&a->confirm==selected.confirm){
            still_allowed=true;break;
        }
    }
    if(!still_allowed){strcpy(message,"Action changed; select it again");data_dirty=true;return;}
    if(send_command(host_ids[selected.host],selected.id,pending,sizeof(pending))){
        snprintf(message,sizeof(message),"Queued: %s",selected.label);pending_since=esp_timer_get_time();
    }else {pending[0]=0;strcpy(message,"Cannot send: broker or clock unavailable");}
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
            rendered_actions[h][i]=hosts[h].actions[i];
            action_t *a=&rendered_actions[h][i];
            lv_obj_t *b=button(body,a->label,8+(i%3)*252,y+(i/3)*68,238,56,action_click,a);
            if(!eligible(h))lv_obj_add_state(b,LV_STATE_DISABLED);
        }
        y+=((hosts[h].count+2)/3)*68+16;
    }
}
static bool service_live(const service_t *s){return !strcmp(s->state,"running")||!strcmp(s->state,"up")||!strcmp(s->state,"healthy");}
static void services_page(void){
    int running=0;for(int i=0;i<service_count;i++)if(service_live(&services[i]))running++;
    char summary[96];
    snprintf(summary,sizeof(summary),"%d up / %d monitored",running,service_count);
    label(body,"Linux services",10,10,380,F24,TEXT);
    lv_obj_t *count=label(body,summary,398,15,355,F16,eligible(1)?GREEN:MUTED);
    lv_obj_set_style_text_align(count,LV_TEXT_ALIGN_RIGHT,0);
    if(!eligible(1))label(body,"Linux agent offline. Last-known status may be stale.",10,47,740,F16,AMBER);
    else if(!strcmp(docker_monitoring,"unavailable"))label(body,"Docker data unavailable. Check the server collector.",10,47,740,F16,AMBER);
    else if(!service_count&&!strcmp(docker_monitoring,"enabled"))label(body,"No containers or health checks found.",10,47,740,F16,MUTED);
    else if(!service_count)label(body,"Docker monitoring is off. Enable it on the Linux server.",10,47,740,F16,MUTED);
    else label(body,"Container state and configured health checks",10,47,740,F16,MUTED);
    for(int i=0;i<service_count;i++){
        service_t *s=&services[i];lv_obj_t *p=panel(body,8,79+i*60,756,52);
        uint32_t accent=!eligible(1)?MUTED:service_live(s)?GREEN:AMBER;
        lv_obj_t *dot=panel(p,14,21,10,10);
        lv_obj_set_style_bg_color(dot,lv_color_hex(accent),0);
        lv_obj_set_style_border_width(dot,0,0);lv_obj_set_style_radius(dot,5,0);
        lv_obj_t *name=label(p,s->name,36,14,490,F20,TEXT);
        lv_label_set_long_mode(name,LV_LABEL_LONG_DOT);
        lv_obj_t *state=label(p,s->state,550,16,188,F16,accent);
        lv_obj_set_style_text_align(state,LV_TEXT_ALIGN_RIGHT,0);
    }
}
static lv_obj_t *clock_block(lv_obj_t *parent,int x,int y,int w,int h,uint32_t color,int radius){
    lv_obj_t *o=panel(parent,x,y,w,h);
    lv_obj_clear_flag(o,LV_OBJ_FLAG_CLICKABLE);
    lv_obj_set_style_bg_color(o,lv_color_hex(color),0);
    lv_obj_set_style_border_width(o,0,0);lv_obj_set_style_radius(o,radius,0);return o;
}
static void make_digit(world_clock_view_t *v,lv_obj_t *p,int index,int x,int y,int w,int h){
    int t=w/6, half=h/2, gap=3, vertical=half-t-2*gap;
    uint32_t dim=0x273b4d;
    v->segments[index][0]=clock_block(p,x+t,y,w-2*t,t,dim,t/2);
    v->segments[index][1]=clock_block(p,x+w-t,y+t+gap,t,vertical,dim,t/2);
    v->segments[index][2]=clock_block(p,x+w-t,y+half+t/2+gap,t,vertical,dim,t/2);
    v->segments[index][3]=clock_block(p,x+t,y+h-t,w-2*t,t,dim,t/2);
    v->segments[index][4]=clock_block(p,x,y+half+t/2+gap,t,vertical,dim,t/2);
    v->segments[index][5]=clock_block(p,x,y+t+gap,t,vertical,dim,t/2);
    v->segments[index][6]=clock_block(p,x+t,y+half-t/2,w-2*t,t,dim,t/2);
    v->masks[index]=-1;
}
static void set_digit(world_clock_view_t *v,int index,int mask){
    if(v->masks[index]==mask)return;
    for(int j=0;j<7;j++){
        bool on=(mask&(1<<j))!=0;
        bool was_on=v->masks[index]>=0&&(v->masks[index]&(1<<j))!=0;
        if(on!=was_on||v->masks[index]<0)
            lv_obj_set_style_bg_color(v->segments[index][j],lv_color_hex(on?v->color:0x273b4d),0);
    }
    v->masks[index]=mask;
}
static void make_world_card(lv_obj_t *parent,desk_zone_t zone,const char *title,int x,int y,int w,int h,bool hero){
    world_clock_view_t *v=&world_views[zone];
    v->color=hero?BLUE:TEXT;
    lv_obj_t *p=panel(parent,x,y,w,h);lv_obj_clear_flag(p,LV_OBJ_FLAG_CLICKABLE);
    label(p,title,16,10,w-110,hero?F24:F20,TEXT);
    v->zone=label(p,"",w-82,13,64,F16,hero?BLUE:MUTED);
    lv_obj_set_style_text_align(v->zone,LV_TEXT_ALIGN_RIGHT,0);
    int dw=hero?90:39,dh=hero?116:64,dx=hero?125:48,dy=hero?51:46,space=hero?12:6;
    for(int i=0;i<4;i++){
        if(i==2){
            int dot=hero?10:6;
            clock_block(p,dx,dy+dh/3,dot,dot,v->color,dot/2);
            clock_block(p,dx,dy+2*dh/3,dot,dot,v->color,dot/2);
            dx+=dot+space;
        }
        make_digit(v,p,i,dx,dy,dw,dh);dx+=dw+space;
    }
    v->ampm=label(p,"",dx+6,dy+dh/2-8,70,hero?F24:F16,hero?BLUE:MUTED);
    v->date=label(p,"",18,hero?176:120,w-38,F16,MUTED);
}
static void idle_refresh(time_t now,bool sync){
    static const int masks[]={0x3f,0x06,0x5b,0x4f,0x66,0x6d,0x7d,0x07,0x7f,0x6f};
    for(int i=0;i<DESK_CLOCK_COUNT;i++){
        world_clock_view_t *v=&world_views[i];desk_clock_t value;
        if(sync&&desk_clock_local(now,(desk_zone_t)i,&value)){
            int hour=value.local.tm_hour%12;if(!hour)hour=12;
            set_digit(v,0,hour>=10?masks[hour/10]:0);set_digit(v,1,masks[hour%10]);
            set_digit(v,2,masks[value.local.tm_min/10]);set_digit(v,3,masks[value.local.tm_min%10]);
            text_changed(v->ampm,value.local.tm_hour<12?"AM":"PM");
            text_changed(v->zone,value.abbreviation);
            char date[64];strftime(date,sizeof(date),"%a, %b %d",&value.local);text_changed(v->date,date);
        }else{
            for(int j=0;j<4;j++)set_digit(v,j,0x40);
            text_changed(v->date,"Waiting for time sync");text_changed(v->ampm,"");text_changed(v->zone,"");
        }
    }
    char s[90];snprintf(s,sizeof(s),"%s  |  %u unread",connected?"Connected":sync?"Offline":"Syncing",unread());
    text_changed(idle_hint,s);
    clock_needs_refresh=false;
}
static void idle_tap(lv_event_t *e){(void)e;leave_idle();}
static void make_idle(lv_obj_t *root){
    idle_cover=panel(root,0,0,800,480);
    lv_obj_set_style_bg_color(idle_cover,lv_color_hex(BG),0);
    lv_obj_set_style_radius(idle_cover,0,0);lv_obj_set_style_border_width(idle_cover,0,0);
    lv_obj_add_flag(idle_cover,LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_event_cb(idle_cover,idle_tap,LV_EVENT_CLICKED,NULL);
    label(idle_cover,"World clocks",18,14,300,F24,TEXT);
    idle_hint=label(idle_cover,"Syncing",330,17,452,F16,MUTED);
    lv_obj_set_style_text_align(idle_hint,LV_TEXT_ALIGN_RIGHT,0);
    make_world_card(idle_cover,DESK_EASTERN,"Eastern",12,56,776,210,true);
    make_world_card(idle_cover,DESK_BC,"British Columbia",12,278,382,160,false);
    make_world_card(idle_cover,DESK_ALBERTA,"Alberta",406,278,382,160,false);
    lv_obj_t *hint=label(idle_cover,"Tap anywhere to return to your dashboard",16,454,768,F16,MUTED);
    lv_obj_set_style_text_align(hint,LV_TEXT_ALIGN_CENTER,0);
    lv_obj_add_flag(idle_cover,LV_OBJ_FLAG_HIDDEN);
}
static void show_idle(void){
    if(idle_visible||!idle_cover||dialog||detail_overlay||sleep_cover||ota_busy())return;
    idle_visible=true;lv_obj_clear_flag(idle_cover,LV_OBJ_FLAG_HIDDEN);
    clock_needs_refresh=true;idle_refresh(time(NULL),clock_ready);
}
static void leave_idle(void){
    if(!idle_visible)return;
    idle_visible=false;lv_obj_add_flag(idle_cover,LV_OBJ_FLAG_HIDDEN);
    lv_disp_trig_activity(lv_disp_get_default());
    overview_dirty=true;
}
static void idle_button(lv_event_t *e){(void)e;show_idle();}
static void privacy(lv_event_t *e){(void)e;private_mode=!private_mode;if(toast){lv_obj_del(toast);toast=NULL;}dirty=true;}
static void toggle_dnd(lv_event_t *e){(void)e;dnd=!dnd;if(dnd&&toast){lv_obj_del(toast);toast=NULL;}dirty=true;}
static void wake(lv_event_t *e){(void)e;board_backlight(true);if(sleep_cover){lv_obj_del(sleep_cover);sleep_cover=NULL;}auto_sleep=false;lv_disp_trig_activity(lv_disp_get_default());}
static void sleep_now(lv_event_t *e){(void)e;if(sleep_cover)return;if(toast){lv_obj_del(toast);toast=NULL;}sleep_cover=lv_btn_create(lv_scr_act());lv_obj_set_size(sleep_cover,800,480);lv_obj_set_pos(sleep_cover,0,0);lv_obj_set_style_bg_color(sleep_cover,lv_color_hex(0),0);lv_obj_add_event_cb(sleep_cover,wake,LV_EVENT_CLICKED,NULL);board_backlight(false);}
static void ota_confirm(lv_event_t *e){const char *b=lv_msgbox_get_active_btn_text(lv_event_get_current_target(e));if(!b)return;if(!strcmp(b,"Update")){strcpy(message,start_ota()?"OTA started; keep power connected":"OTA unavailable or already running");dirty=true;}lv_msgbox_close(dialog);dialog=NULL;}
static void ota(lv_event_t *e){(void)e;if(dialog)return;static const char *choices[]={"Cancel","Update",""};dialog=lv_msgbox_create(NULL,"Firmware update","Install the approved firmware from your local update server?",choices,false);lv_obj_center(dialog);lv_obj_add_event_cb(dialog,ota_confirm,LV_EVENT_VALUE_CHANGED,NULL);}
static void settings_page(void){
    label(body,"Privacy & display",10,8,740,F24,TEXT);
    button(body,private_mode?"Privacy: ON":"Privacy: OFF",8,45,360,50,privacy,NULL);
    button(body,dnd?"Meeting mode: ON":"Meeting mode: OFF",390,45,360,50,toggle_dnd,NULL);
    label(body,"Privacy hides messages. Meeting mode suppresses new message banners.",10,105,745,F16,MUTED);
    button(body,"World clocks",8,150,360,50,idle_button,NULL);
    button(body,"Turn screen off",390,150,360,50,sleep_now,NULL);
    label(body,"Clock screen appears after 60 seconds of inactivity.",10,208,740,F16,MUTED);
    button(body,"Install firmware update",8,238,742,50,ota,NULL);
    char version[80];snprintf(version,sizeof(version),"Firmware: %.31s",esp_app_get_description()->version);
    label(body,version,10,297,740,F16,TEXT);
    label(body,ota_status(),10,322,740,F16,MUTED);
}
static void render(void){
    if(dialog||sleep_cover||detail_overlay||idle_visible)return;
    int scroll=page==rendered_page?lv_obj_get_scroll_y(body):0;dirty=false;data_dirty=false;lv_obj_clean(body);
    for(int i=0;i<5;i++)lv_obj_set_style_bg_color(nav[i],lv_color_hex(i==page?0x25627b:0x1b2b3b),0);
    if(page==0)overview();else if(page==1)inbox_page();else if(page==2)actions_page();else if(page==3)services_page();else settings_page();
    lv_obj_update_layout(body);lv_obj_scroll_to_y(body,scroll,LV_ANIM_OFF);rendered_page=page;
    if(page==0)overview_refresh();
}
static void dismiss_toast(void){if(toast){lv_obj_del(toast);toast=NULL;}}
static void toast_click(lv_event_t *e){(void)e;dismiss_toast();leave_idle();page=1;dirty=true;}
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
    label(root,"Deskboard",18,12,345,F24,TEXT);
    header_status=label(root,"SYNCING",463,17,150,F16,AMBER);
    lv_obj_set_style_text_align(header_status,LV_TEXT_ALIGN_RIGHT,0);
    clock_label=label(root,"--:--",630,12,152,F20,TEXT);
    lv_obj_set_style_text_align(clock_label,LV_TEXT_ALIGN_RIGHT,0);lv_label_set_long_mode(clock_label,LV_LABEL_LONG_DOT);
    body=lv_obj_create(root);lv_obj_set_pos(body,12,55);lv_obj_set_size(body,776,354);
    lv_obj_set_style_bg_opa(body,LV_OPA_TRANSP,0);lv_obj_set_style_border_width(body,0,0);lv_obj_set_style_pad_all(body,0,0);
    lv_obj_set_scroll_dir(body,LV_DIR_VER);lv_obj_set_scrollbar_mode(body,LV_SCROLLBAR_MODE_AUTO);
    footer=label(root,message,16,411,768,F16,MUTED);lv_label_set_long_mode(footer,LV_LABEL_LONG_DOT);
    for(int i=0;i<5;i++)nav[i]=button(root,tabs[i],12+i*156,438,150,38,navigate,(void*)(intptr_t)i);
    render();make_idle(root);show_idle();
}
void dashboard_update(const char *host,const char *kind,const cJSON *data){
    if(num(data,"v")!=1)return;
    int h=!strcmp(host,"linux");host_t *m=&hosts[h];
    if(!strcmp(kind,"status")){m->online=boolean(data,"online");overview_dirty=true;}
    else if(!strcmp(kind,"metrics")){
        m->ts=(time_t)num(data,"ts");m->metrics=true;m->cpu=num(data,"cpu");m->ram=num(data,"ram");m->disk=num(data,"disk");m->gpu=num(data,"gpu");m->temp=num(data,"temperature");m->rx=num(data,"rx_bps");m->tx=num(data,"tx_bps");
        overview_dirty=true;
    }else if(!strcmp(kind,"actions")){
        static action_t staged[MAX_ACTIONS];int count=0;memset(staged,0,sizeof(staged));
        const cJSON *item;cJSON_ArrayForEach(item,field(data,"items")){
            if(count>=MAX_ACTIONS)break;
            action_t *a=&staged[count];memset(a,0,sizeof(*a));
            str(a->id,sizeof(a->id),item,"id");str(a->label,sizeof(a->label),item,"label");
            a->confirm=boolean(item,"confirm");a->host=h;
            if(a->id[0]&&a->label[0])count++;
        }
        if(count!=m->count||memcmp(m->actions,staged,count*sizeof(action_t))){
            memcpy(m->actions,staged,count*sizeof(action_t));m->count=count;
            if(page==2)data_dirty=true;
        }
    }else if(!strcmp(kind,"services")&&h==1){
        static service_t staged[MAX_SERVICES];int count=0;memset(staged,0,sizeof(staged));
        char monitoring[16];str(monitoring,sizeof(monitoring),data,"docker_monitoring");
        const cJSON *item;cJSON_ArrayForEach(item,field(data,"items")){
            if(count>=MAX_SERVICES)break;
            service_t *s=&staged[count];str(s->id,sizeof(s->id),item,"id");str(s->name,sizeof(s->name),item,"name");str(s->state,sizeof(s->state),item,"state");
            if(s->name[0])count++;
        }
        if(count!=service_count||memcmp(services,staged,count*sizeof(service_t))||strcmp(monitoring,docker_monitoring)){
            memcpy(services,staged,count*sizeof(service_t));service_count=count;
            snprintf(docker_monitoring,sizeof(docker_monitoring),"%s",monitoring);
            if(page==3)data_dirty=true;
        }
    }else if(!strcmp(kind,"notifications")){
        notice_t n={0};str(n.id,sizeof(n.id),data,"id");str(n.app,sizeof(n.app),data,"app");str(n.title,sizeof(n.title),data,"title");str(n.body,sizeof(n.body),data,"body");
        if(!n.id[0]||!n.app[0])return;
        for(int i=0;i<notice_count;i++)if(!strcmp(notices[i].id,n.id))return;
        n.ts=(time_t)num(data,"ts");n.unread=true;
        if(notice_count<MAX_NOTICES)notice_count++;
        memmove(notices+1,notices,(notice_count-1)*sizeof(notice_t));notices[0]=n;
        if(!dnd){snprintf(message,sizeof(message),"New notification: %s",n.app);show_toast(&n);}
        overview_dirty=true;clock_needs_refresh=true;if(page==1)data_dirty=true;
    }else if(!strcmp(kind,"results")){
        char id[32];str(id,sizeof(id),data,"id");
        if(pending[0]&&!strcmp(id,pending)){char result[128];str(result,sizeof(result),data,"message");snprintf(message,sizeof(message),"%s: %s",boolean(data,"ok")?"Success":"Failed",result);pending[0]=0;}
    }
}
void dashboard_tick(bool broker,bool sync){
    time_t now=time(NULL);bool second_changed=now!=last_second;
    if(second_changed)last_second=now;
    bool connection_changed=connected!=broker||clock_ready!=sync;
    if(connected!=broker){
        connected=broker;if(!broker){hosts[0].online=false;hosts[1].online=false;}
        snprintf(message,sizeof(message),"%s",broker?"Broker connected":"Broker disconnected");
        overview_dirty=true;clock_needs_refresh=true;
    }
    clock_ready=sync;
    if(connection_changed){
        int status=broker?2:sync?1:0;
        text_changed(header_status,status==2?"CONNECTED":status==1?"OFFLINE":"SYNCING");
        lv_obj_set_style_text_color(header_status,lv_color_hex(broker?GREEN:AMBER),0);
        clock_needs_refresh=true;
    }
    for(int i=0;i<2;i++){
        bool live=fresh(i);
        if(live!=last_fresh[i]){
            last_fresh[i]=live;overview_dirty=true;
            if(page==2||(page==3&&i==1))data_dirty=true;
        }
    }
    if(toast&&esp_timer_get_time()>toast_until&&!board_touch_active())dismiss_toast();
    uint32_t inactive=lv_disp_get_inactive_time(lv_disp_get_default());
    if(!idle_visible&&!sleep_cover&&!dialog&&!detail_overlay&&!toast&&!board_touch_active()
       &&!ota_busy()&&inactive>=CLOCK_IDLE_MS)show_idle();
#if CONFIG_ZATCH_NIGHT_SLEEP
    if(sync){
        struct tm t;localtime_r(&now,&t);
        int start=CONFIG_ZATCH_SLEEP_START,end=CONFIG_ZATCH_SLEEP_END;
        bool night=start>end?(t.tm_hour>=start||t.tm_hour<end):(t.tm_hour>=start&&t.tm_hour<end);
        if(!night&&auto_sleep&&sleep_cover)wake(NULL);
        if(night&&!sleep_cover&&!dialog&&!detail_overlay&&!ota_busy()&&!board_touch_active()&&inactive>(uint32_t)CONFIG_ZATCH_SLEEP_IDLE*60000){
            dismiss_toast();sleep_now(NULL);auto_sleep=true;
        }
    }
#endif
    if(pending[0]&&esp_timer_get_time()-pending_since>40000000){pending[0]=0;strcpy(message,"Action result timed out; check target before retrying");}
    if(second_changed||connection_changed){
        char s[32]="--:--";
        if(sync){struct tm t;localtime_r(&now,&t);desk_clock_format_12(&t,s,sizeof(s));}
        text_changed(clock_label,s);
    }
    const char *ota=ota_status();
    static const char *last_ota;
    if(ota!=last_ota){
        if(last_ota)snprintf(message,sizeof(message),"%s",ota);
        last_ota=ota;if(page==4)data_dirty=true;
    }
    text_changed(footer,message);
    char inbox_text[40];snprintf(inbox_text,sizeof(inbox_text),"Inbox (%u)",unread());text_changed(lv_obj_get_child(nav[1],0),inbox_text);
    if(idle_visible&&!sleep_cover&&(second_changed||clock_needs_refresh))idle_refresh(now,sync);
    // A user-initiated tab/button change is immediate; network-driven structural
    // changes wait until the touch and scroll gesture has completed.
    if(dirty|| (data_dirty&&!board_touch_active()&&inactive>=250&&!lv_obj_is_scrolling(body)))render();
    if(overview_dirty||second_changed)overview_refresh();
}
