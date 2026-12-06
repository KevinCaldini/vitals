# Cria a tarefa agendada que abre o Vitals como administrador quando você entra no Windows,
# sem mostrar a pergunta de permissão toda vez.
param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference = 'Stop'
$user = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $Exe -Argument '--startup'
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Seconds 0) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -Compatibility Win8
$settings.Priority = 5
Register-ScheduledTask -TaskName 'Vitals' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Abre o Vitals (monitor de hardware) ao entrar no Windows.' -Force | Out-Null
