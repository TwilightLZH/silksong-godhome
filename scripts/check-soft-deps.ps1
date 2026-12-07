# [Godhome] 构建后的检查：插件里的类型不能带 UnitySceneRepacker（软依赖：没装前作的玩家没有它）的类型。
# 编译器会把迭代器、lambda 里的变量变成生成类的字段。没装那个插件时，这些类加载不了，
# 游戏自己扫描全部类型（菜单样式 NestedFadeGroup、Json 转换器）就会出错，GameManager 初始化失败，标题菜单出不来。
# 0.10.9 及以前，没装前作的玩家都会碰上（Hk1Probe 的 lambda 里有 RepackedAssets）。
# 查的范围：字段、属性、事件、基类、接口、自定义特性、泛型约束、方法签名（返回值、参数、泛型参数），以及每个方法体里的局部变量/异常捕获取/IL 指令操作数。
# 规则：类型签名与成员声明一律不能出现 UnitySceneRepacker 类型；方法体里允许引用，但该方法必须标有 [MethodImpl(MethodImplOptions.NoInlining)]（防止 JIT 内联导致缺软依赖时崩溃）。
# 用 BepInEx 或 NuGet 缓存里的 Mono.Cecil 只读元数据，不加载插件。
# 用法：powershell -File scripts\check-soft-deps.ps1 -Dll <Godhome.dll> [-Cecil <Mono.Cecil.dll>]
param(
    [Parameter(Mandatory = $true)][string]$Dll,
    [string]$Cecil = ''
)
$ErrorActionPreference = 'Stop'

function Resolve-MonoCecil([string]$explicit) {
    if ($explicit) { return $explicit }
    . (Join-Path $PSScriptRoot 'env.ps1')
    $gameCecil = Join-Path $Godhome.Game 'BepInEx/core/Mono.Cecil.dll'
    if (Test-Path -LiteralPath $gameCecil) { return $gameCecil }

    # 没有安装游戏目录（如 CI 或无游戏环境）时，自动从 NuGet 全局包缓存找 Mono.Cecil.dll。
    $cache = $null
    try {
        $line = dotnet nuget locals global-packages --list 2>$null | Select-Object -First 1
        if ($LASTEXITCODE -eq 0 -and $line -match '^[^:]+:\s*(.+)$') { $cache = $Matches[1].Trim() }
    } catch { }
    $homeDir = if ($env:USERPROFILE) { $env:USERPROFILE } else { $HOME }
    if (-not $cache) { $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $homeDir '.nuget/packages' } }

    $cecilRoot = Join-Path $cache 'mono.cecil'
    if (Test-Path -LiteralPath $cecilRoot) {
        $tfms = if ($PSVersionTable.PSEdition -eq 'Desktop') { @('net40', 'netstandard2.0') } else { @('netstandard2.0', 'net40') }
        $vers = Get-ChildItem -LiteralPath $cecilRoot -Directory | Sort-Object Name -Descending
        foreach ($v in $vers) {
            foreach ($tfm in $tfms) {
                $cand = Join-Path $v.FullName "lib/$tfm/Mono.Cecil.dll"
                if (Test-Path -LiteralPath $cand) { return $cand }
            }
        }
    }
    return $gameCecil
}

$Cecil = Resolve-MonoCecil $Cecil
if (-not (Test-Path -LiteralPath $Cecil)) { throw "[Godhome] 找不到 Mono.Cecil：$Cecil（请传 -Cecil 或先执行 dotnet restore）" }
Add-Type -Path $Cecil
$soft = '^UnitySceneRepacker'

function Test-SoftRef($t) {
    if ($null -eq $t) { return $false }
    if ($t -is [Mono.Cecil.GenericInstanceType]) {
        if (Test-SoftRef $t.ElementType) { return $true }
        foreach ($a in $t.GenericArguments) { if (Test-SoftRef $a) { return $true } }
        return $false
    }
    if ($t -is [Mono.Cecil.TypeSpecification]) { return Test-SoftRef $t.ElementType }
    if ($t -is [Mono.Cecil.GenericParameter]) { return $false }
    $scope = $t.Scope
    return ($scope -is [Mono.Cecil.AssemblyNameReference]) -and ($scope.Name -match $soft)
}

function Test-CustomAttrValue($val) {
    if ($null -eq $val) { return $false }
    if ($val -is [Mono.Cecil.TypeReference]) { return Test-SoftRef $val }
    if ($val -is [Mono.Cecil.CustomAttributeArgument]) {
        if (Test-SoftRef $val.Type) { return $true }
        return Test-CustomAttrValue $val.Value
    }
    if ($val -is [System.Array]) {
        foreach ($el in $val) { if (Test-CustomAttrValue $el) { return $true } }
    }
    return $false
}

function Check-Attributes($owner, [string]$label, $badList) {
    if (-not $owner.HasCustomAttributes) { return }
    foreach ($ca in $owner.CustomAttributes) {
        if (Test-SoftRef $ca.AttributeType) {
            $badList.Add("$label 特性 / attribute: $($ca.AttributeType.FullName)")
            continue
        }
        foreach ($arg in $ca.ConstructorArguments) {
            if (Test-CustomAttrValue $arg) { $badList.Add("$label 特性参数 / attribute arg: $($ca.AttributeType.FullName)") }
        }
        foreach ($na in $ca.Fields) {
            if (Test-CustomAttrValue $na.Argument) { $badList.Add("$label 特性字段 / attribute field $($na.Name): $($ca.AttributeType.FullName)") }
        }
        foreach ($na in $ca.Properties) {
            if (Test-CustomAttrValue $na.Argument) { $badList.Add("$label 特性属性 / attribute prop $($na.Name): $($ca.AttributeType.FullName)") }
        }
    }
}

function Check-GenericConstraints($owner, [string]$label, $badList) {
    if (-not $owner.HasGenericParameters) { return }
    foreach ($gp in $owner.GenericParameters) {
        foreach ($c in $gp.Constraints) {
            $ct = if ($c -is [Mono.Cecil.TypeReference]) { $c } else { $c.ConstraintType }
            if (Test-SoftRef $ct) { $badList.Add("$label 泛型约束 / generic constraint $($gp.Name): $($ct.FullName)") }
        }
    }
}

function Find-SoftRefInBody($method) {
    if (-not $method.HasBody) { return $null }
    foreach ($v in $method.Body.Variables) {
        if (Test-SoftRef $v.VariableType) { return "local $($v.VariableType.FullName)" }
    }
    foreach ($eh in $method.Body.ExceptionHandlers) {
        if (Test-SoftRef $eh.CatchType) { return "catch $($eh.CatchType.FullName)" }
    }
    foreach ($ins in $method.Body.Instructions) {
        $op = $ins.Operand
        if ($null -eq $op) { continue }
        if ($op -is [Mono.Cecil.TypeReference]) {
            if (Test-SoftRef $op) { return "il type $($op.FullName)" }
        } elseif ($op -is [Mono.Cecil.MethodReference]) {
            if (Test-SoftRef $op.DeclaringType) { return "il call $($op.FullName)" }
            if (Test-SoftRef $op.ReturnType) { return "il call return $($op.FullName)" }
            foreach ($p in $op.Parameters) {
                if (Test-SoftRef $p.ParameterType) { return "il call param $($op.FullName)" }
            }
            if ($op -is [Mono.Cecil.GenericInstanceMethod]) {
                foreach ($ga in $op.GenericArguments) {
                    if (Test-SoftRef $ga) { return "il call generic $($op.FullName)" }
                }
            }
        } elseif ($op -is [Mono.Cecil.FieldReference]) {
            if (Test-SoftRef $op.DeclaringType -or (Test-SoftRef $op.FieldType)) { return "il field $($op.FullName)" }
        } elseif ($op -is [Mono.Cecil.MemberReference]) {
            if (Test-SoftRef $op.DeclaringType) { return "il member $($op.FullName)" }
        }
    }
    return $null
}

$mod = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path $Dll).Path)
try {
    $bad = New-Object System.Collections.Generic.List[string]
    $checkedBodies = 0
    $softBodyMethods = 0
    foreach ($type in $mod.GetTypes()) {
        if (Test-SoftRef $type.BaseType) { $bad.Add("$($type.FullName) 基类 / base: $($type.BaseType.FullName)") }
        Check-Attributes $type $type.FullName $bad
        Check-GenericConstraints $type $type.FullName $bad
        foreach ($i in $type.Interfaces) {
            if (Test-SoftRef $i.InterfaceType) { $bad.Add("$($type.FullName) 接口 / interface: $($i.InterfaceType.FullName)") }
        }
        foreach ($f in $type.Fields) {
            if (Test-SoftRef $f.FieldType) { $bad.Add("$($type.FullName) 字段 / field $($f.Name): $($f.FieldType.FullName)") }
            Check-Attributes $f "$($type.FullName).$($f.Name)" $bad
        }
        foreach ($prop in $type.Properties) {
            if (Test-SoftRef $prop.PropertyType) { $bad.Add("$($type.FullName) 属性 / property $($prop.Name): $($prop.PropertyType.FullName)") }
            Check-Attributes $prop "$($type.FullName).$($prop.Name)" $bad
        }
        foreach ($ev in $type.Events) {
            if (Test-SoftRef $ev.EventType) { $bad.Add("$($type.FullName) 事件 / event $($ev.Name): $($ev.EventType.FullName)") }
            Check-Attributes $ev "$($type.FullName).$($ev.Name)" $bad
        }
        foreach ($m in $type.Methods) {
            if (Test-SoftRef $m.ReturnType) { $bad.Add("$($type.FullName) 方法 / method $($m.Name) 返回 / returns: $($m.ReturnType.FullName)") }
            Check-Attributes $m "$($type.FullName).$($m.Name)" $bad
            Check-GenericConstraints $m "$($type.FullName).$($m.Name)" $bad
            foreach ($p in $m.Parameters) {
                if (Test-SoftRef $p.ParameterType) { $bad.Add("$($type.FullName) 方法 / method $($m.Name) 参数 / parameter $($p.Name): $($p.ParameterType.FullName)") }
            }
            if ($m.HasBody) {
                $checkedBodies++
                $bodyRef = Find-SoftRefInBody $m
                if ($bodyRef) {
                    $softBodyMethods++
                    if (-not $m.NoInlining) {
                        $bad.Add("$($type.FullName).$($m.Name) 方法体引用了 UnitySceneRepacker（$bodyRef）但缺少 [MethodImpl(MethodImplOptions.NoInlining)]")
                    }
                }
            }
        }
    }
    if ($bad.Count -gt 0) {
        $bad | ForEach-Object { "  $_" }
        throw "[Godhome] 有 $($bad.Count) 处违反 UnitySceneRepacker 软依赖隔离约束（签名/成员必须用 object，方法体引用必须加 [MethodImpl(MethodImplOptions.NoInlining)]）"
    }
    "软依赖检查通过 / soft dependency check passed: $($mod.Types.Count) 个顶层类型, $checkedBodies 个方法体（$softBodyMethods 个隔离在 NoInlining 方法体内）"
}
finally {
    $mod.Dispose()
}
