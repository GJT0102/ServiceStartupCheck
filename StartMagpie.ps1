$ErrorActionPreference = 'Stop'
try {
    Start-Process -FilePath $env:PANEL_MAGPIE_EXE -ArgumentList $env:PANEL_MAGPIE_ARGS `
        -WorkingDirectory $env:PANEL_MAGPIE_DIR -WindowStyle Hidden `
        -RedirectStandardOutput $env:PANEL_MAGPIE_STDOUT -RedirectStandardError $env:PANEL_MAGPIE_STDERR
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
