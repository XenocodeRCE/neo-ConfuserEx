@{
    baseline = @{
        Description = 'Unobfuscated control'
        Protections = @()
    }
    rename = @{
        Description = 'Rename only'
        Protections = @(@{ id = 'rename' })
    }
    ctrl_flow = @{
        Description = 'Control flow only'
        Protections = @(@{ id = 'ctrl flow' })
    }
    ref_proxy = @{
        Description = 'Reference proxy only'
        Protections = @(@{ id = 'ref proxy' })
    }
    constants = @{
        Description = 'Constants encryption only'
        Protections = @(@{ id = 'constants' })
    }
    resources = @{
        Description = 'Resources only'
        Protections = @(@{ id = 'resources' })
    }
    anti_debug = @{
        Description = 'Anti-debug only'
        Protections = @(@{ id = 'anti debug' })
    }
    anti_dump = @{
        Description = 'Anti-dump only'
        Protections = @(@{ id = 'anti dump' })
    }
    anti_ildasm = @{
        Description = 'Anti-ILDasm only'
        Protections = @(@{ id = 'anti ildasm' })
    }
    anti_tamper = @{
        Description = 'Anti-tamper only'
        Protections = @(@{ id = 'anti tamper' })
    }
    invalid_metadata = @{
        Description = 'Invalid metadata only'
        Protections = @(@{ id = 'invalid metadata' })
    }
    typescramble = @{
        Description = 'Type scrambler only'
        Protections = @(@{ id = 'typescramble' })
    }
    methodimpl = @{
        Description = 'MethodImpl dispatch only'
        Protections = @(@{ id = 'methodimpl' })
    }
    returntype = @{
        Description = 'Return type overloads only'
        Protections = @(@{ id = 'returntype overload' })
    }
    member_collision = @{
        Description = 'Member collision only'
        Protections = @(@{ id = 'member collision' })
    }
    rva_alias = @{
        Description = 'FieldRVA aliases only'
        Protections = @(@{ id = 'rva alias' })
    }
    generic_phantom = @{
        Description = 'Generic phantom proxies only'
        Protections = @(@{ id = 'generic phantom' })
    }
    calli_proxy = @{
        Description = 'Calli indirect proxies only'
        Protections = @(@{ id = 'calli proxy' })
    }
    typedref = @{
        Description = 'TypedRef constant transport only'
        Protections = @(@{ id = 'typedref' })
    }
    eh_stitch = @{
        Description = 'EH region stitching only'
        Protections = @(@{ id = 'eh stitch' })
    }
    array_tables = @{
        Description = 'Multi-dimensional / lower-bound tables only'
        Protections = @(@{ id = 'array tables' })
    }
    state_capsule = @{
        Description = 'State capsule transport only'
        Protections = @(@{ id = 'state capsule' })
    }
    de4dot_trap = @{
        Description = 'de4dot Unicode generic-interface trap only'
        Protections = @(@{ id = 'de4dot trap' })
    }
    modifier_overloads = @{
        Description = 'Custom-modifier method/field overloads only'
        Protections = @(@{ id = 'modifier overloads' })
    }
    ecma_traps = @{
        Description = 'ECMA warning-only metadata traps only'
        Protections = @(@{ id = 'ecma metadata traps' })
    }
    modreq_overloads = @{
        Description = 'Custom-modifier overloads with modreq'
        Protections = @(
            @{ id = 'modifier overloads'; args = @{ useRequiredModifiers = 'true' } }
        )
    }
    type_erasure = @{
        Description = 'One-way static + template instance type erasure only'
        Protections = @(@{ id = 'type erasure' })
    }
    rename_type_erasure = @{
        Description = 'Rename + one-way static + template instance type erasure'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'type erasure' }
        )
    }
    type_erasure_ts = @{
        Description = 'Type erasure + TypeScrambler'
        Protections = @(
            @{ id = 'type erasure' },
            @{ id = 'typescramble' }
        )
    }
    rename_de4dot_trap = @{
        Description = 'Rename + de4dot Unicode generic-interface trap'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'de4dot trap' }
        )
    }
    modreq_proxies = @{
        Description = 'MethodImpl + generic phantom with required modifiers'
        Protections = @(
            @{ id = 'methodimpl'; args = @{ useRequiredModifiers = 'true' } },
            @{ id = 'generic phantom'; args = @{ useRequiredModifiers = 'true' } }
        )
    }
    ideas = @{
        Description = 'Five ideas protections'
        Protections = @(
            @{ id = 'methodimpl' },
            @{ id = 'returntype overload' },
            @{ id = 'member collision' },
            @{ id = 'rva alias' },
            @{ id = 'generic phantom' }
        )
    }
    ideas_plus = @{
        Description = 'Seven metadata/generic/calli protections'
        Protections = @(
            @{ id = 'methodimpl' },
            @{ id = 'returntype overload' },
            @{ id = 'member collision' },
            @{ id = 'rva alias' },
            @{ id = 'generic phantom' },
            @{ id = 'calli proxy' },
            @{ id = 'typedref' }
        )
    }
    rename_ts = @{
        Description = 'Rename + TypeScrambler'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'typescramble' }
        )
    }
    new_stack = @{
        Description = 'Type erasure + all metadata/generic/indirect/EH/table/capsule protections'
        Protections = @(
            @{ id = 'type erasure' },
            @{ id = 'methodimpl' },
            @{ id = 'returntype overload' },
            @{ id = 'member collision' },
            @{ id = 'rva alias' },
            @{ id = 'generic phantom' },
            @{ id = 'calli proxy' },
            @{ id = 'typedref' },
            @{ id = 'eh stitch' },
            @{ id = 'array tables' },
            @{ id = 'state capsule' },
            @{ id = 'modifier overloads' },
            @{ id = 'ecma metadata traps' }
        )
    }
    rename_eh_stitch = @{
        Description = 'Rename + EH stitching'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'eh stitch' }
        )
    }
    rename_array_tables = @{
        Description = 'Rename + multi-dimensional tables'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'array tables' }
        )
    }
    rename_state_capsule = @{
        Description = 'Rename + state capsules'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'state capsule' }
        )
    }
    rename_calli = @{
        Description = 'Rename + calli proxy'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'calli proxy' }
        )
    }
    rename_typedref = @{
        Description = 'Rename + typedref transport'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'typedref' }
        )
    }
    rename_methodimpl = @{
        Description = 'Rename + MethodImpl proxies'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'methodimpl' }
        )
    }
    rename_generic_phantom = @{
        Description = 'Rename + generic phantom proxies'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'generic phantom' }
        )
    }
    rename_new_stack = @{
        Description = 'Rename + all new stack protections'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'type erasure' },
            @{ id = 'methodimpl' },
            @{ id = 'returntype overload' },
            @{ id = 'member collision' },
            @{ id = 'rva alias' },
            @{ id = 'generic phantom' },
            @{ id = 'calli proxy' },
            @{ id = 'typedref' },
            @{ id = 'eh stitch' },
            @{ id = 'array tables' },
            @{ id = 'state capsule' },
            @{ id = 'modifier overloads' },
            @{ id = 'ecma metadata traps' }
        )
    }
    full = @{
        Description = 'Full protection stack'
        Protections = @(
            @{ id = 'rename' },
            @{ id = 'type erasure' },
            @{ id = 'ctrl flow' },
            @{ id = 'ref proxy' },
            @{ id = 'resources' },
            @{ id = 'constants' },
            @{ id = 'anti tamper' },
            @{ id = 'anti debug' },
            @{ id = 'anti dump' },
            @{ id = 'anti ildasm' },
            @{ id = 'invalid metadata' },
            @{ id = 'typescramble' },
            @{ id = 'methodimpl' },
            @{ id = 'returntype overload' },
            @{ id = 'member collision' },
            @{ id = 'rva alias' },
            @{ id = 'generic phantom' },
            @{ id = 'calli proxy' },
            @{ id = 'typedref' },
            @{ id = 'eh stitch' },
            @{ id = 'array tables' },
            @{ id = 'state capsule' },
            @{ id = 'modifier overloads' },
            @{ id = 'ecma metadata traps' },
            @{ id = 'de4dot trap' }
        )
    }
}
