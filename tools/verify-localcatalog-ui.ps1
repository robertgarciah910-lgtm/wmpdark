param(
    [string]$Exe = "C:\Users\adminstrators1\.config\freebuff-desktop\local-projects\ea8c36bc-3c1c-4546-8cda-2ca661042f72\src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe",
    [string]$Track = "You Are My Father",
    [string]$Album = "Why We Worship: Father",
    [string]$Reports = "C:\Users\adminstrators1\.config\freebuff-desktop\local-projects\ea8c36bc-3c1c-4546-8cda-2ca661042f72\reports"
)

# Comprueba el proveedor "Local catalog" dentro de la app real, por UI Automation:
# filtra la biblioteca, abre Tools, deja solo esa fuente, busca y verifica el candidato.
# Deja la app como estaba (casillas restauradas, Tools cerrado, filtro vacío).
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\verify-localcatalog-ui.ps1

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class Win
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder sb, int max);

    public static List<string> Visible(uint target)
    {
        var list = new List<string>();
        EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == target && IsWindowVisible(h))
            {
                var sb = new StringBuilder(512);
                GetWindowTextW(h, sb, 512);
                list.Add(h.ToInt64() + "|" + sb.ToString());
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
"@

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]
$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$otras = @("MusicBrainz", "iTunes", "Deezer", "Discogs", "AcoustID")

function By-Id($scope, $id) {
    return $scope.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $id)))
}

function By-Name($scope, $name) {
    return $scope.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)))
}

function Read-Value($scope, $id) {
    $el = By-Id $scope $id
    if ($null -eq $el) { return "" }
    $p = $null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$p)) { return [string]$p.Current.Value }
    return ""
}

function Set-Value($scope, $id, $text) {
    $el = By-Id $scope $id
    if ($null -eq $el) { return $false }
    $p = $null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$p)) { $p.SetValue($text); return $true }
    return $false
}

function Check-State($el) {
    $p = $null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$p)) { return $p.Current.ToggleState.ToString() }
    return "sin TogglePattern"
}

function Set-Check($el, $on) {
    if ($null -eq $el) { return }
    $p = $null
    if (-not $el.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$p)) { return }
    $quiero = if ($on) { "On" } else { "Off" }
    if ($p.Current.ToggleState.ToString() -ne $quiero) { $p.Toggle() }
}

function Texts-Of($el) {
    $textos = @()
    foreach ($t in $el.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Text)))) {
        if ($t.Current.Name) { $textos += $t.Current.Name }
    }
    return ($textos -join " | ")
}

function Find-Window($proc, $prefix) {
    foreach ($h in [Win]::Visible([uint32]$proc.Id)) {
        $parts = $h.Split("|")
        if ($parts[1] -like $prefix) { return $AE::FromHandle([IntPtr]([int64]$parts[0])) }
    }
    return $null
}

function Open-Tools($main) {
    foreach ($t in $main.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Text)))) {
        if ($t.Current.Name -match "^(Herramientas|Tools)$") {
            $sube = $t
            for ($nivel = 0; $nivel -lt 5 -and $null -ne $sube; $nivel++) {
                $p = $null
                if ($sube.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) { $p.Invoke(); return $true }
                $sube = $walker.GetParent($sube)
            }
        }
    }
    return $false
}

# ---------- 0. la app, abierta o recién lanzada ----------
$proc = Get-Process WmpDark -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $proc) {
    Write-Output "app cerrada: la abro"
    $proc = Start-Process -FilePath $Exe -PassThru
    Start-Sleep -Seconds 15
}

$main = Find-Window $proc "Media Player*"
for ($i = 0; $i -lt 20 -and $null -eq $main; $i++) { Start-Sleep -Seconds 3; $main = Find-Window $proc "Media Player*" }
if ($null -eq $main) { Write-Output "VERDICT: FAIL  sin ventana principal"; exit 2 }

# ---------- 1. filtrar y seleccionar la pista ----------
if (-not (Set-Value $main "SearchBox" $Track)) { Write-Output "VERDICT: FAIL  sin caja de busqueda"; exit 2 }
Start-Sleep -Seconds 3

$grid = By-Id $main "GridList"
$elegido = $null
for ($i = 0; $i -lt 10 -and $null -eq $elegido; $i++) {
    $items = $grid.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::ListItem)))
    if ($items.Count -gt 0) { $elegido = $items[0] } else { Start-Sleep -Seconds 2 }
}
$seleccion = $false
if ($null -ne $elegido) {
    $sp = $null
    if ($elegido.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$sp)) { $sp.Select(); $seleccion = $true }
}
Start-Sleep -Seconds 2

# ---------- 2. abrir Tools ----------
$tools = Find-Window $proc "Tools*"
if ($null -eq $tools) {
    Open-Tools $main | Out-Null
    Start-Sleep -Seconds 6
    $tools = Find-Window $proc "Tools*"
}
if ($null -eq $tools) { Write-Output "VERDICT: FAIL  Tools no abrio"; exit 2 }

$albumCargado = Read-Value $tools "TagAlbumBox"
$tituloCargado = Read-Value $tools "TagTitleBox"
Write-Output ("app: " + $main.Current.Name + " | Tools: " + $tools.Current.Name)
Write-Output ("pista cargada: '" + $tituloCargado + "' del album '" + $albumCargado + "'")

# ---------- 3. dejar solo el catálogo local ----------
$previos = @{}
foreach ($nombre in $otras) {
    $el = By-Name $tools $nombre
    if ($null -ne $el -and $el.Current.ControlType -eq $CT::CheckBox) {
        $previos[$nombre] = Check-State $el
        Set-Check $el $false
    }
}
$catalogo = By-Name $tools "Local catalog"
$traeCasilla = $null -ne $catalogo -and $catalogo.Current.ControlType -eq $CT::CheckBox
if ($traeCasilla) { Set-Check $catalogo $true }

# ---------- 4. buscar ----------
$buscar = By-Id $tools "TagSearchBtn"
$ip = $null
if ($null -eq $buscar -or -not $buscar.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$ip)) {
    Write-Output "VERDICT: FAIL  sin boton de busqueda"; exit 2
}
$ip.Invoke()

$lista = By-Id $tools "TagResults"
$filas = @()
for ($i = 0; $i -lt 20 -and $filas.Count -eq 0; $i++) {
    Start-Sleep -Milliseconds 1500
    foreach ($it in $lista.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::ListItem)))) {
        $filas += (Texts-Of $it)
    }
}
$estado = By-Id $tools "TagStatusText"
$textoEstado = $(if ($null -ne $estado) { $estado.Current.Name } else { "" })
$todo = $filas -join "`n"

Write-Output ("estado: " + $textoEstado)
foreach ($f in $filas) { Write-Output ("  " + $f) }

$c1 = $seleccion
$c2 = $traeCasilla -and ((Check-State $catalogo) -eq "On")
$c3 = ($textoEstado -match "match") -and ($textoEstado -notmatch "failed|Select a file|Tick at least")
$c4 = $todo -match [regex]::Escape($Album)
$c5 = $todo -match [regex]::Escape($Track)
$pasan = @($c1, $c2, $c3, $c4, $c5) | Where-Object { $_ } | Measure-Object | Select-Object -ExpandProperty Count
$verdict = if ($pasan -eq 5) { "VERDICT: PASS  5/5 checks" } else { "VERDICT: FAIL  $pasan/5 checks" }

# ---------- 5. dejar la app como estaba ----------
if ($traeCasilla) { Set-Check $catalogo $true }
foreach ($nombre in $previos.Keys) { Set-Check (By-Name $tools $nombre) ($previos[$nombre] -eq "On") }
$wp = $null
if ($tools.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern, [ref]$wp)) { $wp.Close() }
Start-Sleep -Seconds 2
Set-Value $main "SearchBox" "" | Out-Null

New-Item -ItemType Directory -Force -Path $Reports | Out-Null
$ruta = Join-Path $Reports ("ui-local-catalog-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".json")
@{
    cuando = (Get-Date -Format "yyyy-MM-dd HH:mm:ss")
    app = $main.Current.Name
    ventana = $tools.Current.Name
    pista = $tituloCargado
    album = $albumCargado
    solo_fuente = "Local catalog"
    estado = $textoEstado
    resultados = $filas
    checks = @{ seleccion = $c1; casilla = $c2; estado_busqueda = $c3; album_catalogo = $c4; pista_catalogo = $c5 }
    verdict = $verdict
} | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 $ruta

Write-Output $verdict
Write-Output ("evidencia: " + $ruta)
if ($pasan -ne 5) { exit 1 }
exit 0
