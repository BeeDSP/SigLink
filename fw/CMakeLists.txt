# SigLink bridge firmware: USB CDC <-> I2C, docs/02 + docs/03.
# Targets: esp32c3 (USB-Serial-JTAG) and esp32s2 (TinyUSB CDC on USB-OTG). One build dir per target:
#   idf.py -B build-esp32c3 -DIDF_TARGET=esp32c3 -DSDKCONFIG=build-esp32c3/sdkconfig build
#   idf.py -B build-esp32s2 -DIDF_TARGET=esp32s2 -DSDKCONFIG=build-esp32s2/sdkconfig build
# (sdkconfig.defaults + sdkconfig.defaults.<target> are applied automatically.)
cmake_minimum_required(VERSION 3.16)
include($ENV{IDF_PATH}/tools/cmake/project.cmake)
project(siglink)

if(IDF_TARGET STREQUAL "esp32s2")
    # The plugin holds DTR low. TinyUSB's default makes the CDC TX FIFO overwritable while DTR
    # is low, which would corrupt any response longer than the FIFO: turn that off.
    idf_component_get_property(tusb_lib espressif__tinyusb COMPONENT_LIB)
    target_compile_definitions(${tusb_lib} PUBLIC CFG_TUD_CDC_TX_OVERWRITABLE_IF_NOT_CONNECTED=0)
endif()
