param(
    [string]$Path,
    [string]$Output,

    [ValidateSet('LastWrite','LastAccess')]
    [string]$DateField = 'LastWrite',

    # Inclusive date filtering:
    # Before  -> d <= StartDate
    # After   -> d >= StartDate
    # Between -> StartDate <= d <= EndDate
    [ValidateSet('Before','After','Between')]
    [string]$DateMode,

    [Nullable[datetime]]$StartDate,
    [Nullable[datetime]]$EndDate
)

Import-Module ActiveDirectory
$ErrorActionPreference = 'Stop'
$VerbosePreference = 'SilentlyContinue'

function Assert-NonNull { param([Parameter(Mandatory)]$Value,[Parameter(Mandatory)][string]$Message) if ($null -eq $Value) { throw $Message } }

if ([string]::IsNullOrWhiteSpace($Path))   { throw "PATH is empty: `$Path was not passed from the GUI." }
if ([string]::IsNullOrWhiteSpace($Output)) { throw "OUTPUT is empty: `$Output was not passed from the GUI." }

# ---------- PARAM NORMALIZATION ----------
if ($null -ne $DateMode)  { $DateMode  = $DateMode.Trim()  }
if ($null -ne $DateField) { $DateField = $DateField.Trim() }

if ($StartDate) { $StartDate = $StartDate.Value.Date }  # saatleri at
if ($EndDate)   { $EndDate   = $EndDate.Value.Date   }

# PS 5.1 compatible string formatting (if/else instead of ?? operator)
$paramMode  = if ($DateMode)  { $DateMode }  else { "<null>" }
$paramField = if ($DateField) { $DateField } else { "<null>" }
$paramStart = if ($StartDate) { $StartDate.ToString('dd.MM.yyyy') } else { '-' }
$paramEnd   = if ($EndDate)   { $EndDate.ToString('dd.MM.yyyy') }   else { '-' }

Write-Host ("[PARAM] Mode={0}; Field={1}; Start={2}; End={3}" -f $paramMode, $paramField, $paramStart, $paramEnd)

# ---------- PATH HELPERS ----------
function Convert-ToLongPath {
    param([string]$p)
    if ([string]::IsNullOrWhiteSpace($p)) { return $p }
    if ($p.StartsWith('\\?\'))           { return $p }
    if ($p.StartsWith('\\'))             { return ('\\?\UNC\' + $p.TrimStart('\')) }
    return ('\\?\' + $p)
}
function To-NormalPath {
    param([string]$p)
    if ([string]::IsNullOrWhiteSpace($p)) { return $p }
    if ($p -like '\\?\UNC\*') { return '\\' + $p.Substring(8) }
    if ($p -like '\\?\*')     { return $p.Substring(4) }
    return $p
}

# ---------- ID HELPERS ----------
function Should-ExcludeIdentity {
    param([string]$name)
    if (-not $name) { return $true }
    $n = $name.Trim()
    if ($n -match '^S-\d+-\d+') {
        try {
            $sidObj = New-Object System.Security.Principal.SecurityIdentifier($n)
            $wellKnown = @(
                [System.Security.Principal.WellKnownSidType]::WorldSid,
                [System.Security.Principal.WellKnownSidType]::AuthenticatedUserSid,
                [System.Security.Principal.WellKnownSidType]::LocalSystemSid,
                [System.Security.Principal.WellKnownSidType]::LocalServiceSid,
                [System.Security.Principal.WellKnownSidType]::NetworkServiceSid,
                [System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid,
                [System.Security.Principal.WellKnownSidType]::BuiltinUsersSid,
                [System.Security.Principal.WellKnownSidType]::CreatorOwnerSid,
                [System.Security.Principal.WellKnownSidType]::CreatorGroupSid
            )
            foreach ($t in $wellKnown) { if ($sidObj.IsWellKnown($t)) { return $true } }
        } catch {}
        if ($n -match '^S-1-5-') { return $true }
    }
    if ($n -match '^(?i:BUILTIN\\)')                     { return $true }
    if ($n -match '^(?i:NT AUTHORITY\\)')                { return $true }
    if ($n -match '^(?i:NT SERVICE\\TrustedInstaller)$') { return $true }
    if ($n -match '^(?i:CREATOR (OWNER|GROUP))$')        { return $true }
    if ($n -match '^(?i:Everyone)$')                     { return $true }
    if ($n -match '^(?i:Authenticated Users)$')          { return $true }
    return $false
}

# ---------- DATE FILTER ----------
function Matches-DateFilter {
    param([DateTime]$LastWriteTime,[DateTime]$LastAccessTime)

    if ([string]::IsNullOrWhiteSpace($DateMode)) { return $true }

    $d = if ($DateField -ieq 'LastAccess') { $LastAccessTime.Date } else { $LastWriteTime.Date }

    switch -Regex ($DateMode) {
        '^(?i)Before$' {
            if ($StartDate) { return ($d -le $StartDate) } else { return $true }
        }
        '^(?i)After$' {
            if ($StartDate) { return ($d -ge $StartDate) } else { return $true }
        }
        '^(?i)Between$' {
            if ($StartDate -and $EndDate) { return ($d -ge $StartDate -and $d -le $EndDate) } else { return $true }
        }
        default { return $true }
    }
}

# ---------- CACHES ----------
$GroupCache  = @{}
$UserCache   = @{}
$DomainCache = @{}
$SidCache    = @{}
$AclCache    = @{}
$ACL_CACHE_MAX   = 15000
$MAX_USERCACHE   = 50000
$MAX_GROUPCACHE  = 20000

function Split-DomainSam { param([string]$identity)
    if ($identity -match '\\') {
        $parts = $identity.Split('\',2)
        return [PSCustomObject]@{ Domain=$parts[0]; Sam=$parts[1] }
    } else { return [PSCustomObject]@{ Domain=$null; Sam=$identity } }
}
function Get-DomainInfo { param([string]$netbios)
    if ([string]::IsNullOrWhiteSpace($netbios)) { return $null }
    if ($DomainCache.ContainsKey($netbios)) { return $DomainCache[$netbios] }
    try {
        $d = Get-ADDomain -Identity $netbios
        $info = @{ DNSRoot=$d.DNSRoot; DN=$d.DistinguishedName }
        $DomainCache[$netbios] = $info; return $info
    } catch { $DomainCache[$netbios]=$null; return $null }
}
function Format-User([object]$u) {
    if ($null -eq $u) { return "" }
    $name = if ([string]::IsNullOrWhiteSpace($u.Name)) { "" } else { $u.Name }
    $mail = if ([string]::IsNullOrWhiteSpace($u.Mail)) { "" } else { $u.Mail }
    $eid  = if ([string]::IsNullOrWhiteSpace($u.EmployeeID)) { "" } else { $u.EmployeeID }
    return "$name | $mail | $eid"
}
function _CacheSet($k,$v){ $script:UserCache[$k]=$v; return $v }
function Get-UserInfoByDN { param([string]$dn)
    $key = "dn::$dn"
    if ($UserCache.ContainsKey($key)) { return $UserCache[$key] }
    try { $u = Get-ADUser $dn -Properties Mail,Name,UserPrincipalName,EmployeeID; return _CacheSet $key (Format-User $u) }
    catch { return _CacheSet $key $dn }
}
function Get-UserInfoBySID { param([string]$sid)
    $key = "sid::$sid"
    if ($UserCache.ContainsKey($key)) { return $UserCache[$key] }
    try { $u = Get-ADUser -Identity $sid -Properties Mail,Name,UserPrincipalName,EmployeeID; if ($u) { return _CacheSet $key (Format-User $u) } }
    catch {}
    return _CacheSet $key $sid
}
function Get-UserInfoBySam { param([string]$sam,[string]$netbiosDomain)
    if ($sam -and $sam.EndsWith('$')) { return $sam }
    $dom = Get-DomainInfo $netbiosDomain
    if ($dom -ne $null) {
        $key = "sam::$sam@$($dom.DNSRoot)"
        if ($UserCache.ContainsKey($key)) { return $UserCache[$key] }
        try { $u = Get-ADUser -LDAPFilter "(sAMAccountName=$sam)" -Server $dom.DNSRoot -SearchBase $dom.DN -Properties Mail,Name,EmployeeID
              if ($u) { return _CacheSet $key (Format-User $u) } } catch {}
        return _CacheSet $key $sam
    }
    $key2 = "sam::$sam"
    if ($UserCache.ContainsKey($key2)) { return $UserCache[$key2] }
    try { $u2 = Get-ADUser -Filter "SamAccountName -eq '$sam'" -Properties Mail,Name,UserPrincipalName,EmployeeID
          if ($u2) { return _CacheSet $key2 (Format-User $u2) } } catch {}
    return _CacheSet $key2 $sam
}
function Get-GroupMembersBySam { param([string]$sam,[string]$netbiosDomain)
    $dom = Get-DomainInfo $netbiosDomain
    if ($dom -ne $null) { $g = Get-ADGroup -LDAPFilter "(sAMAccountName=$sam)" -Server $dom.DNSRoot -SearchBase $dom.DN -ErrorAction SilentlyContinue }
    else { $g = Get-ADGroup -Filter "SamAccountName -eq '$sam'" -ErrorAction SilentlyContinue }
    if ($g) {
        $members = Get-ADGroupMember -Identity $g.DistinguishedName -Recursive -ErrorAction Stop |
                   Where-Object { $_.objectClass -eq 'user' } |
                   ForEach-Object { Get-UserInfoByDN -dn $_.DistinguishedName }
        return ($members | Sort-Object -Unique)
    }
    return @()
}
function Resolve-ADPeople { param([string]$sid,[string]$ntName)
    if ([string]::IsNullOrWhiteSpace($ntName) -or $ntName -eq 'No accessible group') { return @() }
    if ($sid -and $sid -match '^S-\d+-\d+') {
        try { $u = Get-ADUser -Identity $sid -Properties Mail,Name,EmployeeID -ErrorAction Stop
              if ($u) { return ,(Format-User $u) } } catch {}
    }
    $ns  = Split-DomainSam -identity $ntName
    $sam = $ns.Sam; $net = $ns.Domain
    if ($sam) {
        $trySam = Get-UserInfoBySam -sam $sam -netbiosDomain $net
        if ($trySam -ne $sam) { return ,$trySam }
    }
    if ($sid -and $sid -match '^S-\d+-\d+') {
        if ($GroupCache.ContainsKey($sid)) { return $GroupCache[$sid] }
        try {
            $g = Get-ADGroup -Identity $sid -ErrorAction Stop
            if ($g) {
                $people = Get-ADGroupMember -Identity $g.DistinguishedName -Recursive -ErrorAction Stop |
                          Where-Object { $_.objectClass -eq 'user' } |
                          ForEach-Object { Get-UserInfoByDN -dn $_.DistinguishedName }
                $people = ($people | Sort-Object -Unique)
                if ($GroupCache.Count -gt $MAX_GROUPCACHE) { $GroupCache.Clear() }
                $GroupCache[$sid] = $people; return $people
            }
        } catch {}
    }
    if ($sam) {
        if ($GroupCache.ContainsKey($sam)) { return $GroupCache[$sam] }
        try {
            $people = Get-GroupMembersBySam -sam $sam -netbiosDomain $net
            if ($people.Count -gt 0) {
                if ($GroupCache.Count -gt $MAX_GROUPCACHE) { $GroupCache.Clear() }
                $GroupCache[$sam] = $people; return $people
            }
        } catch {}
    }
    return @()
}

function Escape-CsvField {
    param([string]$s)
    if ($null -eq $s) { return "" }
    $needsQuotes = $s -match '[",\r\n]'
    $s2 = $s -replace '"','""'
    if ($needsQuotes) { return '"' + $s2 + '"' } else { return $s2 }
}

$dir = Split-Path -Parent $Output
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$bufferSize = 1MB

# -------- PASS 1: maxMembers (yalnız filtreye uyan) --------
$maxMembers = 0
Get-ChildItem -Path $Path -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
    if (-not (Matches-DateFilter -LastWriteTime $_.LastWriteTime -LastAccessTime $_.LastAccessTime)) { return }
    Write-Progress -Activity 'Pass1 - counting members' -Status $_.FullName

    $fullPath = $_.FullName
    if ($fullPath -match 'System Volume Information|\\\$Recycle\.Bin') { return }

    $lp = Convert-ToLongPath -p $fullPath
    try {
        $acl  = Get-Acl -LiteralPath $lp -ErrorAction Stop
        Assert-NonNull -Value $acl -Message "Get-Acl null: $lp"
        $sddl = $acl.GetSecurityDescriptorSddlForm('Access')
        Assert-NonNull -Value $sddl -Message "SDDL yok: $lp"

        if (-not $AclCache.ContainsKey($sddl)) {
            $rules = $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])
            Assert-NonNull -Value $rules -Message "Access rules null: $lp"

            $accessList = New-Object System.Collections.Generic.List[object]
            foreach ($access in $rules) {
                $sidObj = $access.IdentityReference
                Assert-NonNull -Value $sidObj -Message "IdentityReference null: $lp"
                $sidStr = $sidObj.Value
                if (-not $SidCache.ContainsKey($sidStr)) {
                    try { $nt = $sidObj.Translate([System.Security.Principal.NTAccount]).Value } catch { $nt = $sidStr }
                    $SidCache[$sidStr] = $nt
                }
                $accessList.Add([PSCustomObject]@{
                    Sid              = $sidStr
                    Identity         = $SidCache[$sidStr]
                    FileSystemRights = $access.FileSystemRights
                })
            }
            if ($AclCache.Count -gt $ACL_CACHE_MAX) { $AclCache.Clear() }
            $AclCache[$sddl] = $accessList
        } else { $accessList = $AclCache[$sddl] }

        foreach ($acc in $accessList) {
            if (Should-ExcludeIdentity -name $acc.Identity) { continue }
            $people = @( Resolve-ADPeople -sid $acc.Sid -ntName $acc.Identity )
            if ($people.Count -eq 0) { $people = @($acc.Identity) }
            if ($people.Count -gt $maxMembers) { $maxMembers = $people.Count }
        }
    } catch { }
}

# -------- PASS 2: HEADER + STREAMING ROWS --------
$sw = New-Object System.IO.StreamWriter($Output, $false, $utf8NoBom, $bufferSize)
$sw.NewLine = "`r`n"

$headers = @('ParentFolder','FileName','NetworkPath','Type','LastWriteDate','LastAccessDate','Identity','FileSystemRights','AccessStatus')
for ($i=1; $i -le $maxMembers; $i++) { $headers += "Person$i","Mail$i","EmpID$i" }

try {
    $sw.WriteLine( ($headers | ForEach-Object { Escape-CsvField $_ }) -join ',' )

    $FLUSH_INTERVAL = 2000
    $rowsWritten = 0

    Get-ChildItem -Path $Path -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
        if (-not (Matches-DateFilter -LastWriteTime $_.LastWriteTime -LastAccessTime $_.LastAccessTime)) { return }

        $fullPath = $_.FullName
        if ($fullPath -match 'System Volume Information|\\\$Recycle\.Bin') { return }

        Write-Information -Tags 'FILE' -MessageData $fullPath

        $parentFolder = Split-Path -Parent $fullPath
        $fileName     = Split-Path -Leaf   $fullPath
        $type         = if ($_.PSIsContainer) { "Folder" } else { [System.IO.Path]::GetExtension($fullPath) }
        if (-not $type) { $type = "File" }

        $lp = Convert-ToLongPath -p $fullPath
        $networkPath = To-NormalPath -p $lp

        try {
            $acl  = Get-Acl -LiteralPath $lp -ErrorAction Stop
            Assert-NonNull -Value $acl -Message "Get-Acl null: $lp"
            $sddl = $acl.GetSecurityDescriptorSddlForm('Access')
            Assert-NonNull -Value $sddl -Message "SDDL yok: $lp"

            if (-not $AclCache.ContainsKey($sddl)) {
                $rules = $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])
                Assert-NonNull -Value $rules -Message "Access rules null: $lp"
                $accessList = New-Object System.Collections.Generic.List[object]
                foreach ($access in $rules) {
                    $sidObj = $access.IdentityReference
                    Assert-NonNull -Value $sidObj -Message "IdentityReference null: $lp"
                    $sidStr = $sidObj.Value
                    if (-not $SidCache.ContainsKey($sidStr)) {
                        try { $nt = $sidObj.Translate([System.Security.Principal.NTAccount]).Value } catch { $nt = $sidStr }
                        $SidCache[$sidStr] = $nt
                    }
                    $accessList.Add([PSCustomObject]@{
                        Sid              = $sidStr
                        Identity         = $SidCache[$sidStr]
                        FileSystemRights = $access.FileSystemRights
                    })
                }
                if ($AclCache.Count -gt $ACL_CACHE_MAX) { $AclCache.Clear() }
                $AclCache[$sddl] = $accessList
            } else { $accessList = $AclCache[$sddl] }

            $emitted = 0
            foreach ($acc in $accessList) {
                if (Should-ExcludeIdentity -name $acc.Identity) { continue }

                $people = @( Resolve-ADPeople -sid $acc.Sid -ntName $acc.Identity )
                if ($people.Count -eq 0) { $people = @($acc.Identity) }

                $row = @(
                    Escape-CsvField $parentFolder
                    Escape-CsvField $fileName
                    Escape-CsvField $networkPath
                    Escape-CsvField $type
                    Escape-CsvField ($_.LastWriteTime.ToString('dd-MM-yyyy'))
                    Escape-CsvField ($_.LastAccessTime.ToString('dd-MM-yyyy'))
                    Escape-CsvField $acc.Identity
                    Escape-CsvField ([string]$acc.FileSystemRights)
                    Escape-CsvField "OK"
                )

                for ($i=0; $i -lt $maxMembers; $i++) {
                    if ($i -lt $people.Count) {
                        $val = [string]$people[$i]
                        if ($val -match '\s\|\s') {
                            $parts = $val -split '\s\|\s', 3
                            $person = $parts[0]
                            $mail = if ($parts.Count -ge 2) { $parts[1] } else { "" }
                            $eid  = if ($parts.Count -ge 3) { $parts[2] } else { "" }
                        } else { $person = $val; $mail=""; $eid="" }
                        $row += (Escape-CsvField $person)
                        $row += (Escape-CsvField $mail)
                        $row += (Escape-CsvField $eid)
                    } else {
                        $row += "" ; $row += "" ; $row += ""
                    }
                }

                $sw.WriteLine( ($row -join ',') )
                $rowsWritten++; if (($rowsWritten % $FLUSH_INTERVAL) -eq 0) { $sw.Flush() }
                $emitted++
            }

            if ($emitted -eq 0) {
                $row = @(
                    Escape-CsvField $parentFolder
                    Escape-CsvField $fileName
                    Escape-CsvField $networkPath
                    Escape-CsvField $type
                    Escape-CsvField ($_.LastWriteTime.ToString('dd-MM-yyyy'))
                    Escape-CsvField ($_.LastAccessTime.ToString('dd-MM-yyyy'))
                    Escape-CsvField "No accessible group"
                    Escape-CsvField ""
                    Escape-CsvField "OK"
                )
                for ($i=0; $i -lt $maxMembers; $i++) { $row += "" ; $row += "" ; $row += "" }
                $sw.WriteLine( ($row -join ',') )
                $rowsWritten++; if (($rowsWritten % $FLUSH_INTERVAL) -eq 0) { $sw.Flush() }
            }

        } catch {
            $row = @(
                Escape-CsvField $parentFolder
                Escape-CsvField $fileName
                Escape-CsvField $networkPath
                Escape-CsvField $type
                Escape-CsvField ($_.LastWriteTime.ToString('dd-MM-yyyy'))
                Escape-CsvField ($_.LastAccessTime.ToString('dd-MM-yyyy'))
                Escape-CsvField ""
                Escape-CsvField ""
                Escape-CsvField "ACCESS_DENIED"
            )
            for ($i=0; $i -lt $maxMembers; $i++) { $row += "" ; $row += "" ; $row += "" }
            $sw.WriteLine( ($row -join ',') )
            $rowsWritten++; if (($rowsWritten % $FLUSH_INTERVAL) -eq 0) { $sw.Flush() }
        }
    }

} finally {
    $sw.Flush()
    $sw.Dispose()
}

Write-Host "CSV complete: $Output"
