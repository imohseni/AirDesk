#include "../vendor/UxPlay/lib/compat.h"
#include "../vendor/UxPlay/lib/mdnsd/mdnsd.h"
#include <stdio.h>
#include <string.h>

/* Advertises a distinct test service for 15 seconds, without starting AirPlay. */
int main(void)
{
    WSADATA data;
    if (WSAStartup(MAKEWORD(2, 2), &data)) return 1;
    mdnsd_t *daemon = mdnsd_init("PopCornAirplay-Discovery-Test.local");
    if (!daemon) return 2;
    mdnsd_service_t service = {0};
    strcpy(service.type, "_popcornairplay-test._tcp.local");
    strcpy(service.name, "PopCornAirplay Probe._popcornairplay-test._tcp.local");
    service.port = 12345;
    service.registered = 1;
    mdnsd_txt_add(&service.txt, "test", "1");
    mdnsd_set_services(daemon, &service, NULL);
    if (mdnsd_start(daemon)) { mdnsd_destroy(daemon); return 3; }
    mdnsd_announce(daemon, MDNSD_TTL_SERVICE);
    Sleep(15000);
    mdnsd_goodbye(daemon, &service);
    mdnsd_destroy(daemon);
    WSACleanup();
    return 0;
}
