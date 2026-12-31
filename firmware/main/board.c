#include "board.h"
#include "driver/gpio.h"
#include "driver/i2c.h"
#include "esp_lcd_panel_ops.h"
#include "esp_lcd_panel_rgb.h"
#include "esp_heap_caps.h"
#include "esp_timer.h"
#include "esp_log.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "lvgl.h"

#define W 800
#define H 480
#define PORT I2C_NUM_0
#define GT911 0x5d
static uint8_t io = 0xff;
static esp_lcd_panel_handle_t panel;
static lv_disp_draw_buf_t drawbuf;
static lv_disp_drv_t display;
static lv_indev_drv_t touch;
static lv_point_t last_point;
static bool touching = false;
static uint8_t touch_addr = GT911;
bool board_touch_active(void) { return touching; }
static const char *TAG="board";

static esp_err_t write_byte(uint8_t address, uint8_t value) {
    return i2c_master_write_to_device(PORT,address,&value,1,pdMS_TO_TICKS(100));
}
static esp_err_t pin(int n,bool high) {
    if(high) io|=1u<<n; else io&=~(1u<<n);
    return write_byte(0x38,io);
}
esp_err_t board_backlight(bool enabled) { return pin(2,enabled); }
static esp_err_t gt_read(uint16_t reg,uint8_t *data,size_t n) {
    uint8_t a[]={reg>>8,reg&255};
    return i2c_master_write_read_device(PORT,touch_addr,a,2,data,n,pdMS_TO_TICKS(25));
}
static void gt_clear(void) {
    uint8_t a[]={0x81,0x4e,0};
    i2c_master_write_to_device(PORT,touch_addr,a,3,pdMS_TO_TICKS(25));
}
static void touch_read(lv_indev_drv_t *driver,lv_indev_data_t *d) {
    (void)driver;
    uint8_t status=0;
    if(gt_read(0x814e,&status,1)==ESP_OK) {
        if(status&0x80) {
            touching=false;
            if((status&0x0f)>0 && (status&0x0f)<=5) {
                uint8_t point[8];
                if(gt_read(0x814f,point,sizeof(point))==ESP_OK) {
                    int x=point[1]|(point[2]<<8), y=point[3]|(point[4]<<8);
                    if(x<W && y<H){last_point.x=x;last_point.y=y;touching=true;}
                }
            }
            gt_clear();
        }
    } else touching=false;
    d->point=last_point;d->state=touching?LV_INDEV_STATE_PR:LV_INDEV_STATE_REL;
}
static void flush(lv_disp_drv_t *d,const lv_area_t *a,lv_color_t *pixels) {
    esp_lcd_panel_draw_bitmap(panel,a->x1,a->y1,a->x2+1,a->y2+1,pixels);
    lv_disp_flush_ready(d);
}
static void tick(void *unused) { (void)unused; lv_tick_inc(2); }

esp_err_t board_init(void) {
    i2c_config_t bus={.mode=I2C_MODE_MASTER,.sda_io_num=8,.scl_io_num=9,.sda_pullup_en=GPIO_PULLUP_ENABLE,.scl_pullup_en=GPIO_PULLUP_ENABLE,.master.clk_speed=400000};
    ESP_ERROR_CHECK(i2c_param_config(PORT,&bus));
    ESP_ERROR_CHECK(i2c_driver_install(PORT,I2C_MODE_MASTER,0,0,0));
    // CH422G: output state before switching into output mode.
    io=0xff & ~(1u<<2) & ~(1u<<1) & ~(1u<<3);
    ESP_ERROR_CHECK(write_byte(0x38,io));
    ESP_ERROR_CHECK(write_byte(0x24,0x01));
    // Pull GT911 INT low at reset to select address 0x5d.
    gpio_set_direction(GPIO_NUM_4,GPIO_MODE_OUTPUT);
    gpio_set_level(GPIO_NUM_4,0);
    vTaskDelay(pdMS_TO_TICKS(20));
    ESP_ERROR_CHECK(pin(1,true));
    vTaskDelay(pdMS_TO_TICKS(60));
    gpio_set_direction(GPIO_NUM_4,GPIO_MODE_INPUT);
    ESP_ERROR_CHECK(pin(3,true));
    uint8_t id[4];
    if(gt_read(0x8140,id,4)!=ESP_OK) {
        touch_addr=0x14;
        if(gt_read(0x8140,id,4)!=ESP_OK) ESP_LOGW(TAG,"Touch device not detected");
    }
    esp_lcd_rgb_panel_config_t rgb={
        .clk_src=LCD_CLK_SRC_DEFAULT,
        .timings={.pclk_hz=16000000,.h_res=W,.v_res=H,
            .hsync_pulse_width=48,.hsync_back_porch=88,.hsync_front_porch=40,
            .vsync_pulse_width=3,.vsync_back_porch=32,.vsync_front_porch=13,
            .flags={.pclk_active_neg=true}},
        .data_width=16,.bits_per_pixel=16,.num_fbs=1,.bounce_buffer_size_px=W*10,
        .hsync_gpio_num=46,.vsync_gpio_num=3,.de_gpio_num=5,.pclk_gpio_num=7,.disp_gpio_num=-1,
        .data_gpio_nums={14,38,18,17,10,39,0,45,48,47,21,1,2,42,41,40},
        .flags={.fb_in_psram=true}};
    ESP_ERROR_CHECK(esp_lcd_new_rgb_panel(&rgb,&panel));
    ESP_ERROR_CHECK(esp_lcd_panel_reset(panel));
    ESP_ERROR_CHECK(esp_lcd_panel_init(panel));
    lv_init();
    lv_color_t *buf=heap_caps_malloc(W*30*sizeof(lv_color_t),MALLOC_CAP_SPIRAM|MALLOC_CAP_8BIT);
    if(!buf)return ESP_ERR_NO_MEM;
    lv_disp_draw_buf_init(&drawbuf,buf,NULL,W*30);
    lv_disp_drv_init(&display);
    display.hor_res=W; display.ver_res=H; display.flush_cb=flush; display.draw_buf=&drawbuf;
    lv_disp_t *disp=lv_disp_drv_register(&display);
    if(!disp)return ESP_ERR_NO_MEM;
    // Preserve the proven LCD timings; reduce UI refresh and input poll intervals.
    if(disp->refr_timer)lv_timer_set_period(disp->refr_timer,20);
    lv_indev_drv_init(&touch); touch.type=LV_INDEV_TYPE_POINTER;touch.read_cb=touch_read;
    if(!lv_indev_drv_register(&touch))return ESP_ERR_NO_MEM;
    if(touch.read_timer)lv_timer_set_period(touch.read_timer,16);
    const esp_timer_create_args_t t={.callback=tick,.name="lvgl_tick"};
    esp_timer_handle_t timer;
    ESP_ERROR_CHECK(esp_timer_create(&t,&timer));
    ESP_ERROR_CHECK(esp_timer_start_periodic(timer,2000));
    return board_backlight(true);
}
