#define _WIN32_WINNT 0x0A00
#include <winsock2.h>
#include <windows.h>
#include <windns.h>
#include <stdio.h>
#include <wchar.h>

static HANDLE completed;
static volatile DWORD result;
static VOID WINAPI complete(DWORD status, PVOID context, PDNS_SERVICE_INSTANCE instance) {
    (void)context;
    result = status;
    if (instance) DnsServiceFreeInstance(instance);
    SetEvent(completed);
}
int main(void) {
    WCHAR host[256] = {0};
    DWORD length = 240;
    if (!GetComputerNameExW(ComputerNameDnsHostname, host, &length)) return 1;
    wcscat(host, L".local");
    PCWSTR keys[] = {L"test"}, values[] = {L"1"};
    PDNS_SERVICE_INSTANCE instance = DnsServiceConstructInstance(
        L"PopCornAirplay Probe._popcornairplay-test._tcp.local", host, NULL, NULL, 12345, 0, 0, 1, keys, values);
    if (!instance) return 2;
    completed = CreateEventW(NULL, TRUE, FALSE, NULL);
    DNS_SERVICE_REGISTER_REQUEST request = {0};
    request.Version = DNS_QUERY_REQUEST_VERSION1;
    request.pServiceInstance = instance;
    request.pRegisterCompletionCallback = complete;
    DWORD status = DnsServiceRegister(&request, NULL);
    printf("Register returned %lu\n", status); fflush(stdout);
    if (status != DNS_REQUEST_PENDING || WaitForSingleObject(completed, 8000) != WAIT_OBJECT_0) return 3;
    printf("Register callback %lu\n", result); fflush(stdout);
    if (result != ERROR_SUCCESS) return 4;
    Sleep(12000);
    ResetEvent(completed);
    status = DnsServiceDeRegister(&request, NULL);
    if (status == DNS_REQUEST_PENDING) WaitForSingleObject(completed, 8000);
    DnsServiceFreeInstance(instance);
    CloseHandle(completed);
    return 0;
}
