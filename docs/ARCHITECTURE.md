# Especificación de Arquitectura e Ingeniería — IPLeak Desktop Guard

Este documento detalla las decisiones de arquitectura de bajo nivel, protocolos de red, modelo de precedencia del Firewall de Windows (WFP/COM) y síntesis digital de audio que permiten que **IPLeak Desktop Guard** opere en un ejecutable nativo de **~118 KB** con **0.0% de uso de CPU en estado estable**.

---

## 1. Filosofía de Diseño: Cero Motores Web Embebidos

Las utilidades modernas de monitoreo de escritorio suelen construirse sobre Electron/Chromium o WebView2, consumiendo entre `150 MB` y `350 MB` de RAM privada y manteniendo múltiples subprocesos GPU/Renderer activos.

**IPLeak Desktop Guard** compila directamente contra el subsistema nativo de Windows:
- **Renderizado Gráfico**: `GDI+` con `OptimizedDoubleBuffer`, `SmoothingMode.AntiAlias` y `TextRenderingHint.ClearTypeGridFit`, escalado dinámicamente por DPI real del monitor (`SetProcessDPIAware`).
- **Composición DWM (Desktop Window Manager)**: Integración por P/Invoke con `dwmapi.dll` (`DwmSetWindowAttribute`, atributos `DWMWA_WINDOW_CORNER_PREFERENCE = 33` y `DWMWA_BORDER_COLOR = 34`) para esquinas redondeadas aceleradas por GPU en Windows 11.
- **Anclaje al Subsistema de Escritorio**:
  - Estilo extendido `WS_EX_TOOLWINDOW (0x00000080)` para omitir el widget de `Alt+Tab` y de la barra de tareas.
  - Interceptación de `WM_SYSCOMMAND` (`SC_MINIMIZE = 0xF020`) en `WndProc` y vinculación de propietario (`GWLP_HWNDPARENT`) hacia `Progman` cuando opera en modo escritorio, evitando que `Win + M` o `Win + D` oculten el monitor.

---

## 2. Motores de Auditoría de Fugas de Red (`src/LeakScanner.cs`)

### 2.1 Detección IPv4 e IPv6 Dual-Stack
- Fuerza la resolución por familia de protocolos mediante los endpoints dedicados `https://ipv4.ipleak.net/json/` y `https://ipv6.ipleak.net/json/` sobre TLS 1.2 / TLS 1.3 (`SecurityProtocolType`), con conmutación automática (`failover`) hacia `ip-api.com` en IPv4.
- Extrae dirección pública, ASN (`AS_NUMBER`), nombre de organización ISP, geolocalización y bandera de nodo de salida Tor.

### 2.2 Sondeo Binario UDP STUN — RFC 5389 (Equivalente Nativo a Fugas WebRTC)
En los navegadores web, las fugas WebRTC ocurren porque el motor ICE envía paquetes **UDP STUN** directamente a través de la pila del sistema operativo, eludiendo con frecuencia proxies HTTP/SOCKS o túneles mal enrutados.

`LeakScanner.QueryStunPublicIpv4Async()` construye manualmente una trama binaria **RFC 5389 STUN Binding Request** de exactamente **20 bytes** sin librerías externas:

```text
 0                   1                   2                   3
 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|0 0|     STUN Message Type     |         Message Length        |  0x0001 | 0x0000
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|                         Magic Cookie                          |  0x2112A442
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|                                                               |
|                     Transaction ID (96 bits)                  |  12 random bytes
|                                                               |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
```

Al recibir el `Binding Success Response (0x0101)` desde `stun.cloudflare.com:3478` o `stun.l.google.com:19302`, el decodificador recorre los atributos TLV alineados a 4 bytes y decodifica `XOR-MAPPED-ADDRESS (0x0020)` aplicando XOR byte a byte contra la *Magic Cookie* (`0x21`, `0x12`, `0xA4`, `0x42`). Si la IP pública UDP difiere de la IPv4 del túnel HTTPS, se declara inmediatamente **Fuga Crítica UDP/WebRTC**.

### 2.3 Barrido Multifuente de Entropía DNS (21 Sondas Paralelas)
Para descubrir servidores DNS recursivos secundarios, balanceadores *round-robin* del ISP o fugas por *Smart Multi-Homed Name Resolution* (SMHNR) de Windows, el escáner lanza 21 consultas con subdominios criptográficamente únicos (sin caché) a través de tres motores independientes:
1. **Sesión nativa `ipleak.net`**: Token de sesión de 40 caracteres + etiquetas aleatorias hacia `https://{session}-{label}.ipleak.net/dnsdetection/`.
2. **Motor EDNS (`edns.ip-api.com`)**: 6 subdominios aleatorios de 32 caracteres (`http://{rand32}.edns.ip-api.com/json`) que devuelven instantáneamente la IP y geolocalización del resolutor recursivo.
3. **Barrido autoritativo `bash.ws`**: 10 resoluciones DNS nativas concurrentes (`{1..10}.{leak_id}.bash.ws`) acotadas con `Task.WhenAny(..., Task.Delay(1800))` para no bloquear por reintentos `NXDOMAIN` del cliente DNS de Windows, recolectando luego todos los servidores registrados y enriqueciéndolos vía `https://ipleak.net/json/{dns_ip}`.

---

## 3. Arquitectura del Doble Kill Switch y Guardia de Procesos (`src/KillSwitchManager.cs`)

### 3.1 Resolución Rápida en Modo Kernel/Usuario (`QueryFullProcessImageName`)
En lugar de usar `Process.MainModule.FileName` de .NET (que lanza excepciones `Win32Exception` lentas al cruzar fronteras WOW64 o procesos protegidos), `KillSwitchManager` abre un descriptor ligero mediante Win32 API:
- `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, false, pid)`
- `QueryFullProcessImageNameW(...)`

Esto permite inventariar el 100% de las rutas ejecutables activas en el sistema en **menos de 2 milisegundos**.

### 3.2 Modelo de Precedencia en Windows Defender Firewall (`HNetCfg.FwPolicy2`)
En Windows Filtering Platform / Windows Firewall, las reglas explícitas de acción `NET_FW_ACTION_BLOCK (0)` tienen **precedencia estricta** sobre las reglas `ALLOW`.
- **Modo 1 — Kill Switch Global (*Fail-Closed* Real, `FullVpnKillSwitch`)**:
  - Respalda la política saliente previa en `%ProgramData%\IPLeakDesktopGuard\lockdown.state` (permitiendo recuperación automática al reiniciar o con `--restore-network`) y cambia `DefaultOutboundAction = BLOCK` en los perfiles Domain, Private y Public (`1, 2, 4`). Así, cualquier proceso nuevo o servicio `svchost` queda bloqueado por defecto.
  - Inyecta reglas salientes explícitas `BLOCK` (`IPLeakGuard_Block_*`) sobre todos los procesos activos y navegadores para anular cualquier regla `ALLOW` previa de terceros, sincronizando procesos recién abiertos de forma asíncrona cada `1.0 s`.
  - **Lista Blanca Estricta (*Split-Recovery Whitelist*)**: Solo permite ejecutables ubicados dentro de rutas administrativas de `Program Files` para clientes VPN (`Proton\VPN`, `WireGuard`, `OpenVPN`, `Mullvad VPN`) y `IPLeakWidget.exe`. Ningún binario en rutas escribibles por el usuario puede eludir el bloqueo.
- **Modo 2 — Navegación con IP Propia + Bloqueo Exclusivo de Antigravity (`LocalIpBlockAntigravity`)**:
  - Libera todas las reglas globales (`IPLeakGuard_Block_*`, `IPLeakGuard_Allow_*`) y restaura `DefaultOutboundAction` para permitir navegación directa sin VPN y sin alarma.
  - Mantiene reglas de bloqueo saliente en Firewall (`IPLeakGuard_AgyOnly_*`) exclusivamente sobre todos los ejecutables cacheados de **Antigravity IDE** (`Antigravity.exe`, `resources\bin\language_server.exe`, `elevate.exe`).
  - Ejecuta además un interceptor de procesos cada `500 ms` que impide que `Antigravity.exe` permanezca abierto o sea iniciado accidentalmente mientras la IP activa no esté verificada en EE.UU. (con cierre ordenado previo al `Kill()` al cambiar de modo).

---

## 4. Síntesis Digital PCM de la Sirena de Emergencia (`src/EmergencySiren.cs`)

Para evitar depender de archivos `.wav` externos y garantizar una alerta acústica inconfundible, `EmergencySiren` sintetiza en memoria RAM un búfer RIFF WAVE (`44,100 Hz`, `16-bit Mono PCM`, `1.10 s` por ciclo):

$$f(t) = 640 + 860 \cdot p^{0.82} + 28 \sin(36\pi t), \quad p = \frac{t}{0.68}$$

La señal combina la frecuencia fundamental con el segundo y tercer armónico para maximizar la inteligibilidad acústica en altavoces pequeños o auriculares:

$$x(t) = A(t) \cdot \Big( 0.62 \sin(\phi_1) + 0.25 \sin(2\phi_1) + 0.13 \sin(3\phi_1) \Big)$$

El flujo `MemoryStream` resultante se reproduce en bucle mediante `SoundPlayer.PlayLooping()` directamente en el mezclador de audio del sistema operativo con **0.0% de carga de CPU**.
