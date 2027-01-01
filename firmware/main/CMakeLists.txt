idf_component_register(SRCS "main.c" "board.c" "dashboard.c" "desk_clock.c" "clock_font.c" "ota_request.c"
    INCLUDE_DIRS "." REQUIRES driver esp_lcd esp_wifi esp_event esp_netif nvs_flash mqtt json esp_timer esp_hw_support esp_psram app_update esp_https_ota
    EMBED_TXTFILES "ca.pem")
