// Ordinary DM sources, compiled by the pinned upstream compiler for regression tests.
/world/New()
    return

/proc/test_waitfor()
    world << "caller-start"
    detached_worker()
    world << "caller-after"

/proc/detached_worker()
    set waitfor = 0
    world << "worker-start"
    sleep(1)
    world << "worker-end"

/proc/test_spawn_copy()
    var/local_value = 1
    spawn(1)
        world << "spawn-local=[local_value]"
    local_value = 2
    world << "parent-local=[local_value]"

/proc/test_shared_list()
    var/list/values = list(1)
    spawn(1)
        world << "spawn-list=[values[1]]"
    values[1] = 2

/proc/test_zero_delay()
    spawn(0)
        world << "spawn-zero"
    world << "before-zero"
    sleep(0)
    world << "after-zero"

/proc/test_negative_spawn()
    spawn(-1)
        world << "spawn-negative"
    world << "after-negative"

/proc/test_arithmetic()
    var/value = 2
    value += 3
    if(value == 5)
        world << "arithmetic-ok"
    else
        world << "arithmetic-bad"

/proc/test_fractional_modulo_error()
    var/a = 1
    var/b = 0.5
    world << a % b

/proc/test_integer_modulo()
    var/a = 5.9
    var/b = 2.1
    world << "mod=[a % b]"
    a = -5.9
    world << "mod=[a % b]"
    a = -2147483648
    b = -1
    world << "mod=[a % b]"

/proc/test_negative_spawn_recursion()
    spawn(-1)
        test_negative_spawn_recursion()

/proc/test_world_static()
    world << "time=[world.time], fps=[world.fps]"

/proc/test_world_tick_usage()
    world << world.tick_usage

/proc/test_world_contents()
    world << world.contents

/proc/test_world_realtime()
    world << world.realtime

/proc/test_literal_lists()
    var/list/numbers = literal_numbers()
    var/list/strings = literal_strings()
    var/list/resources = literal_resources()
    world << "numbers=[numbers.len]:[numbers[1]],[numbers[2]],[numbers[3]]"
    world << "strings=[strings.len]:[strings[1]],[strings[2]],[strings[3]]"
    world << "resources=[resources.len]:[resources[1]],[resources[2]]"

/proc/test_reference_lists()
    var/list/shared = list(1)
    var/list/values = literal_refs(shared, shared)
    shared[1] = 7
    var/list/first = values[1]
    var/list/second = values[2]
    world << "references=[values.len]:[first[1]],[second[1]]"
    first[1] = 9
    world << "shared=[shared[1]],[second[1]]"

/proc/literal_numbers()
    return list(3, 1, 3)

/proc/literal_strings()
    return list("third", "first", "third")

/proc/literal_resources()
    return list('semantics.dm', 'semantics.dme')

/proc/literal_refs(a, b)
    return list(a, b)

var/init_count = 0
/proc/count_initializer()
    init_count += 1
    return init_count

/datum/init_marker
    var/value
    New()
        value = count_initializer()

/datum/construction_parent
    var/datum/init_marker/parent_value = new /datum/init_marker
    var/list/values = list(1)
    var/argument_value = 0
    New(value)
        argument_value = value
        return 99

/datum/construction_parent/child
    var/datum/init_marker/child_value = new /datum/init_marker
    New(value)
        ..(value + 1)
        return 123

/proc/test_datum_initialization()
    var/datum/construction_parent/child/first = new(4)
    var/datum/construction_parent/child/second = new(8)
    first.values[1] = 7
    world << "init=[first.parent_value.value],[first.child_value.value],[second.parent_value.value],[second.child_value.value]"
    world << "args=[first.argument_value],[second.argument_value]"
    world << "lists=[first.values[1]],[second.values[1]]"
    world << "distinct=[first != second]"

/datum/sleeping_constructor
    var/value = 0
    New(argument)
        world << "new-start"
        sleep(1)
        value = argument
        world << "new-end"
        return 99

/proc/test_sleeping_constructor()
    world << "caller-start"
    var/datum/sleeping_constructor/result = new(7)
    world << "caller-result=[result.value]"

/datum/detached_constructor
    var/value = 1
    New()
        set waitfor = 0
        world << "detached-start"
        sleep(1)
        value = 2
        world << "detached-end"

/proc/test_detached_constructor()
    var/datum/detached_constructor/result = new
    world << "detached-result=[result.value]"
    sleep(1)
    world << "detached-later=[result.value]"

/datum/nested_constructor
    var/datum/sleeping_constructor/child
    New()
        child = new /datum/sleeping_constructor(11)

/proc/test_nested_constructor()
    var/datum/nested_constructor/result = new
    world << "nested-result=[result.child.value]"

/proc/test_dynamic_datum()
    var/path = /datum/construction_parent
    var/datum/construction_parent/result = new path(6)
    world << "dynamic=[result.argument_value]"

/proc/test_native_creation_error()
    var/obj/result = new /obj
    return result

/proc/test_plain_datum()
    var/datum/result = new /datum
    world << "plain=[result.type == /datum]"

/datum/recursive_constructor
    New()
        new /datum/recursive_constructor

/proc/test_constructor_depth()
    new /datum/recursive_constructor

/proc/test_native_datum_error()
    new /exception

/proc/test_datum_parent_type()
    var/datum/construction_parent/child/result = new(0)
    world << "parent=[result.parent_type == /datum/construction_parent]"

/proc/test_datum_vars_error()
    var/datum/result = new /datum
    world << result.vars

/proc/test_datum_parent_write_error()
    var/datum/result = new /datum
    result.parent_type = /datum

/datum/construction_parent/inherited_only

/proc/test_inherited_initializer()
    var/datum/construction_parent/inherited_only/result = new(3)
    world << "inherited=[result.parent_value.value],[result.argument_value]"

/datum/detached_nested_constructor
    var/datum/sleeping_constructor/child
    New()
        set waitfor = 0
        child = new /datum/sleeping_constructor(12)
        world << "outer-done"

/proc/test_detached_nested_constructor()
    var/datum/detached_nested_constructor/result = new
    world << "outer-returned=[result.child == null]"
    sleep(1)
    world << "outer-later=[result.child.value]"

/datum/method_parent
    var/value = 0
    proc/compute(a, b)
        value = a * 10 + b
        return value
    proc/identity()
        return src
    proc/user_context()
        return usr
    proc/relay(datum/method_parent/target)
        return target.compute(2, 3)
    proc/sleeping(a)
        world << "method-start=[value]"
        sleep(1)
        value = a
        world << "method-end=[value]"
        return value
    proc/detached(a)
        set waitfor = 0
        world << "method-detached-start"
        sleep(1)
        value = a
        world << "method-detached-end=[value]"

/datum/method_parent/child
    compute(a, b)
        return ..() + 100

/proc/test_instance_dispatch()
    var/datum/method_parent/first = new /datum/method_parent/child
    var/datum/method_parent/second = new
    world << "override=[first.compute(4, 5)]"
    world << "relay=[first.relay(second)]"
    world << "receivers=[first.value],[second.value]"
    world << "identity=[first.identity() == first],[second.identity() == second]"
    world << "usr=[first.user_context() == null]"

/proc/test_sleeping_method()
    var/datum/method_parent/target = new
    world << "method-result=[target.sleeping(6)]"
    world << "method-caller=[target.value]"

/proc/test_detached_method()
    var/datum/method_parent/target = new
    target.detached(9)
    world << "method-caller=[target.value]"
    sleep(1)
    world << "method-later=[target.value]"

/proc/test_null_method()
    var/datum/method_parent/target
    target.compute(1, 2)

/proc/test_missing_method()
    var/datum/target = new
    target:missing_method()

/proc/test_native_method()
    world.Profile()

/datum/method_recursive
    proc/recurse()
        return src.recurse()

/proc/test_method_depth()
    var/datum/method_recursive/target = new
    target.recurse()

/proc/test_nonobject_method()
    var/target = 7
    target:compute(1, 2)

/proc/test_named_method_error()
    var/datum/method_parent/target = new
    target.compute(b = 2, a = 1)

/datum/empty_method_owner
    proc/noop()
    proc/self_noop()
        return noop()

/datum/empty_method_owner/child
    noop()
        return ..()

/proc/test_empty_methods()
    var/datum/empty_method_owner/target = new
    var/datum/empty_method_owner/child/child = new
    world << "empty=[target.noop() == null],[target.self_noop() == null],[child.noop() == null]"

/proc/test_inherited_native_method()
    var/datum/empty_method_owner/target = new
    target.Read(null)

/datum/cache_parent
    var/scalar = 4
    var/text_value = "parent"
    var/type_value = /datum/cache_parent
    var/resource_value = 'semantics.dm'
    var/list/items = list(1, list(2))

/datum/cache_parent/child
    scalar = 7

var/datum/cache_parent/cache_last

/proc/test_cache_allocate()
    cache_last = new /datum/cache_parent/child


/datum/storage_only
    var/scalar = 7
    var/nullable = null
    var/text_value = "base"

var/datum/storage_only/storage_last
var/storage_seen

/proc/test_storage_allocate()
    storage_last = new /datum/storage_only

/proc/test_storage_read(value)
    storage_seen = value:scalar

/proc/test_storage_write(value, replacement)
    value:scalar = replacement

/proc/test_storage_read_type(value)
    storage_seen = value:type

/proc/test_storage_read_extra(value)
    storage_seen = value:extra


/datum/type_family
/datum/type_family/zeta
/datum/type_family/alpha
/datum/type_family/zeta/deep
/datum/type_elsewhere
    parent_type = /datum/type_family/zeta

var/list/types_result

/proc/test_typesof(value)
    types_result = typesof(value)

/proc/test_typesof_multiple(first, second)
    types_result = typesof(first, second, first)

/proc/test_typesof_empty()
    types_result = typesof()

/proc/test_typesof_ignored(value)
    types_result = typesof(null, 5, 'semantics.dm', value)

/proc/test_typesof_repeat(value, start, limit)
    for (var/i = start; i < limit; i += 1)
        types_result = typesof(value)

/proc/test_typesof_subtract(value)
    types_result = typesof(value) - value


/proc/test_list_subtract(first, second)
    types_result = first - second

/proc/test_list_remove(first, second)
    first -= second

/proc/test_list_subtract_twice(first)
    types_result = first - null
    types_result = first - null


var/enum_count
var/enum_last

/proc/test_enum(values)
    enum_count = null
    var/value
    for(value in values)
        enum_count += 1
        world << "value=[value]"
    enum_last = value

/proc/test_enum_capture(values)
    enum_count = null
    for(var/value in values)
        enum_last = value
        enum_count += 1
        sleep(1)

/proc/test_enum_break(values)
    var/value
    for(value in values)
        if(value == 2)
            break
        world << "before=[value]"
    enum_last = value

/proc/test_enum_continue(values)
    for(var/value in values)
        if(value == 2)
            continue
        world << "continue=[value]"

/proc/enum_callee(values)
    for(var/value in values)
        world << "inner=[value]"

/proc/test_enum_nested(values)
    for(var/value in values)
        world << "outer=[value]"
        enum_callee(values)

/proc/test_enum_early(values)
    for(var/value in values)
        enum_last = value
        return

/proc/test_enum_spawn(values)
    for(var/value in values)
        spawn(0)
            world << "spawn=[value]"
        world << "parent=[value]"

/proc/enum_detached(values)
    set waitfor = 0
    for(var/value in values)
        world << "detached=[value]"
        sleep(1)

/proc/test_enum_detached(values)
    enum_detached(values)
    world << "caller"

/proc/test_enum_wire(value)
    return


/proc/test_enum_nested_same(values)
    for(var/outer in values)
        for(var/inner in values)
            world << "[outer]:[inner]"

/proc/test_enum_filtered(values)
    for(var/datum/type_family/value in values)
        enum_count += 1


/datum/initial_parent
    var/scalar = 4
    var/nullable = 5
    var/list/items = list(1)
    var/static/shared = 9
    var/type_value = /datum/initial_parent
    var/resource_value = 'semantics.dm'

/datum/initial_parent/child
    scalar = 7
    nullable = null

/datum/initial_effect
    var/scalar = 11
    var/effect = list(initial_effect_helper())

/proc/initial_effect_helper()
    world << "initial-side-effect"
    return 12

var/initial_result
var/datum/initial_parent/initial_owner

/proc/test_initial_allocate()
    initial_owner = new /datum/initial_parent/child

/proc/test_initial(owner)
    initial_result = initial(owner:scalar)

/proc/test_initial_wire(owner, key)
    return

/filter
    var/scalar = 13

/proc/initial_owner_evaluation(owner)
    world << "initial-owner-evaluated"
    return owner

/proc/test_initial_owner_evaluation(owner)
    initial_result = initial(initial_owner_evaluation(owner):scalar)

// fexists consults only an explicitly injected tracked-source snapshot.
var/file_snapshot_result
/proc/test_file_snapshot(value)
    file_snapshot_result = fexists(value)
/proc/test_file_snapshot_read(value)
    file_snapshot_result = file2text(value)

/proc/test_file_snapshot_checked_read(checked_path, read_path)
    file_snapshot_result = fexists(checked_path)
    file_snapshot_result = file2text(read_path)

/proc/test_file_snapshot_literal()
    file_snapshot_result = fexists('semantics.dm')
/proc/test_file_snapshot_file(value)
    file_snapshot_result = fexists(file(value))
/proc/test_file_snapshot_omitted()
    file_snapshot_result = fexists()

/proc/test_text_snapshot_twice(value)
    file_snapshot_result = file2text(value)
    file_snapshot_result = file2text(value)
/proc/test_text_snapshot_literal()
    file_snapshot_result = file2text('semantics.dm')
/proc/test_text_snapshot_omitted()
    file_snapshot_result = file2text()

var/split_result
/proc/test_split_default(text, delimiter)
    split_result = splittext(text, delimiter)
/proc/test_split_arguments(text, delimiter, start, end, include)
    split_result = splittext(text, delimiter, start, end, include)
/proc/test_split_twice(text, delimiter)
    split_result = splittext(text, delimiter)
    split_result = splittext(text, delimiter)

/proc/test_split_boot_budget()
    split_result = splittext("split-boot-placeholder", ",")
    spawn(0)
        split_result = splittext("split-boot-placeholder", ",")

// Selected as a startup body by the host-side budget profile tests.
/proc/test_startup_profile_text()
    split_result = splittext(file2text("startup.txt"), ",")
    file_snapshot_result = file2text("startup.txt")

// Selected as global initialization only by the startup-session tests.
/proc/test_startup_global_init()
    init_count = 1
    world << "startup prefix"
    spawn(0)
        init_count += 10
        world << "startup due=[init_count]"
    spawn(1)
        init_count += 100
        world << "startup later"
    if(file2text("startup.txt") == "ok")
        init_count = 2

/proc/test_dispatch_globals()
    var/result = dispatch_sum(2, 0)
    spawn(-1)
        world << "outer"
        spawn(-1)
            world << "inner"
            sleep(1)
            world << "resumed"
        world << "outer-end"
    spawn(0)
        world << "due"
    init_count = result
    world << "global=[result]"

/proc/test_dispatch_world()
    world << "world-started"

/proc/dispatch_sum(seed, start)
    var/datum/init_marker/marker = new
    for(var/i = start; i < 2; i += 1)
        seed += count_initializer()
    return seed + marker.value

/proc/test_dispatch_nested_fault()
    spawn(-1)
        spawn(-1)
            test_world_tick_usage()

/proc/test_dispatch_spin()
    while(TRUE)
        init_count += 1

// Reduced version of Civ13's registration during New().
var/list/registry
var/list/registry_alias
var/datum/registry_member/registry_member
var/registry_result
/datum/registry_member/New()
    registry += src

/proc/test_registry_constructor(list/source)
    registry = source
    registry_alias = registry
    registry_member = new

/proc/test_registry_argument(target, item)
    registry_result = (target += item)

/proc/test_registry_local(target, item)
    var/list/local_registry = target
    local_registry += item
    registry_result = local_registry

/proc/test_registry_indexed(list/holder, item)
    holder[1] += item

/proc/test_registry_reservation(list/target, item, slots)
    var/list/reserved[slots]
    if (reserved.len == slots)
        registry_result = (target += item)

var/istype_result

/proc/test_istype_dynamic(candidate, target)
    istype_result = istype(candidate, target)

/proc/test_istype_literal(candidate)
    istype_result = istype(candidate, /datum/type_family/zeta)

/proc/test_istype_inferred(datum/type_family/zeta/candidate)
    istype_result = istype(candidate)

/proc/test_istype_allocate()
    istype_result = new /datum/type_elsewhere

var/mob/nullspace_probe/first_offmap_mob
var/mob/nullspace_probe/second_offmap_mob
var/offmap_failure
var/offmap_probe_delay = 0
var/list/offmap_membership_result

/mob/nullspace_probe
    var/list/marker = list(0)
    var/const/stable = 11
    New(location)
        report_offmap_mob("parent", src)
        ..()

/mob/nullspace_probe/opaque
    opacity = 1

/mob/nullspace_probe/opaque/child
    New(location)
        report_offmap_mob("child", src)
        ..()
        report_offmap_mob("returned", src)
        if(offmap_failure == "fault")
            test_world_tick_usage()
        if(offmap_failure == "spin")
            test_dispatch_spin()
        if(offmap_failure == "spawn")
            spawn(offmap_probe_delay)
                world << "deferred constructor"
        if(offmap_failure == "immediate spawn")
            spawn(-1)
                world << "immediate constructor"
        if(offmap_failure == "sleep")
            sleep(1)
        if(offmap_failure == "nested")
            new /datum/init_marker

/proc/report_offmap_mob(phase, mob/nullspace_probe/subject)
    world << "[phase] [subject.loc == null] [subject.x] [subject.y] [subject.z] [subject in world] [subject in world.contents] [subject.opacity] [subject.marker[1]]"

/proc/test_offmap_startup()
    first_offmap_mob = new /mob/nullspace_probe/opaque/child()
    second_offmap_mob = new /mob/nullspace_probe(null)
    first_offmap_mob.marker[1] = 7

/proc/test_offmap_after()
    report_offmap_mob("first", first_offmap_mob)
    report_offmap_mob("second", second_offmap_mob)

/proc/test_offmap_membership(value)
    offmap_membership_result = list((value in world), (value in world.contents))

/proc/test_offmap_failure(mode)
    offmap_failure = mode
    first_offmap_mob = new /mob/nullspace_probe/opaque/child()

/proc/test_offmap_abort()
    test_offmap_failure("fault")

/proc/test_offmap_budget()
    test_offmap_failure("spin")

/proc/test_offmap_spawn()
    test_offmap_failure("spawn")

/proc/test_offmap_immediate_spawn()
    test_offmap_failure("immediate spawn")

/proc/test_offmap_sleep()
    test_offmap_failure("sleep")

/proc/test_offmap_nested()
    test_offmap_failure("nested")

/proc/test_offmap_placed()
    var/mob/nullspace_probe/location = new
    new /mob/nullspace_probe(location)

/proc/test_offmap_extra_args()
    new /mob/nullspace_probe(null, 2)

/proc/test_offmap_set_opacity(value)
    first_offmap_mob.opacity = value

/proc/test_offmap_set_loc()
    first_offmap_mob.loc = second_offmap_mob

/proc/test_offmap_read_contents()
    world << first_offmap_mob.contents

/proc/test_offmap_dynamic()
    var/kind = /mob/nullspace_probe
    first_offmap_mob = new kind(null)

/proc/test_offmap_write_const(target)
    target:stable = 12

var/list/offmap_initializer_observation

/proc/test_offmap_one_opaque_mob()
    first_offmap_mob = new /mob/nullspace_probe/opaque/child(null)

// The test installs this compiled body in nullspace_probe's initializer slot.
/mob/nullspace_probe/proc/observe_offmap_initializer()
    offmap_initializer_observation = list(src, opacity, (src in world), (src in world.contents), loc, x, y, z, marker)
    marker = list(0)

var/mob/offmap_deferred/child/deferred_mob
var/list/deferred_capture

/mob/offmap_deferred
    var/list/shared_values = list("initial")
    New(location)
        ..()
        if(offmap_failure == "helper")
            queue_outside_new()
        var/local_value = "local at spawn"
        var/list/alias = shared_values
        location = "argument at spawn"
        . = "result at spawn"
        spawn(10)
            if(!client)
                deferred_capture = list(src, client, usr, location, local_value, alias, alias[1], ., world.time)
                world << "callback"
        local_value = "local after spawn"
        location = "argument after spawn"
        . = "result after spawn"
        alias[1] = "shared edit"
        alias = null
        world << "parent returned"

/mob/offmap_deferred/child
    New(location)
        world << "child entered"
        ..()
        world << "child returned"

/proc/test_offmap_deferred_startup()
    deferred_mob = new /mob/offmap_deferred/child(null)
    world << "caller returned"

/proc/test_offmap_deferred_fault()
    test_offmap_deferred_startup()
    test_world_tick_usage()

/mob/offmap_deferred/proc/queue_outside_new()
    spawn(10)
        world << "helper callback"

/proc/test_offmap_deferred_helper()
    offmap_failure = "helper"
    test_offmap_deferred_startup()

/datum/registry_member/temporary
    var/registered_before_return
    New()
        ..()
        registered_before_return = registry[registry.len] == src
        registry -= src

/datum/registry_member/proc/Remove(item)
    return 17

/proc/test_registry_temporary(list/source)
    registry = source
    registry_alias = registry
    registry_member = new /datum/registry_member/temporary

/proc/test_registry_remove_argument(target, item)
    registry_result = (target -= item)

/proc/test_registry_remove_local(target, item)
    var/list/local_registry = target
    local_registry -= item
    registry_result = local_registry

/proc/test_registry_remove_index(list/holder, item)
    holder[1] -= item

/proc/test_registry_remove_field(datum/cache_parent/holder, item)
    holder.items -= item

/proc/test_registry_remove_call(list/target, item)
    registry_result = target.Remove(item)

/proc/test_registry_remove_pair(list/target, item)
    registry_result = target.Remove(item, item)

/proc/test_registry_remove_named(list/target, item)
    registry_result = target.Remove(Item1 = item)

/proc/test_registry_remove_no_args(list/target)
    registry_result = target.Remove()

/proc/test_registry_find_call(list/target, item)
    registry_result = target.Find(item)

// The lexical path deliberately differs from the effective parent hierarchy.
/datum/mask_alias
    parent_type = /obj/screen/fixture_mask/deep

var/datum/offmap_hud/fixture_hud
var/mob/nullspace_probe/hud_mob
var/obj/screen/last_screen
var/screen_mode

/obj/screen
    layer = 20
    plane = 15
    var/list/marker = list("screen initial")
    var/list/init_seen
    var/list/new_seen
    var/list/appearance_in_new
    var/mob/parentmob
    New(new_name, new_screen_loc, mob/new_parentmob, new_icon, new_state)
        parentmob = new_parentmob
        new_seen = list(src, loc, x, y, z, (src in world), (src in world.contents), opacity, marker[1], new_name, new_screen_loc, parentmob, new_icon, new_state)
        if(screen_mode == "observe mask")
            appearance_in_new = list(src, type, parent_type, icon, icon_state, screen_loc, layer, plane, mouse_opacity, name)
        last_screen = src
        world << "screen New"
        if(screen_mode == "spawn")
            spawn(10)
                world << "screen callback"
        if(screen_mode == "nested")
            new /datum/storage_only
        if(screen_mode == "sleep")
            sleep(1)
        if(screen_mode == "fault")
            test_world_tick_usage()
        if(screen_mode == "spin")
            test_dispatch_spin()
        if(screen_mode == "super")
            ..()

/obj/screen/proc/observe_screen_initializer()
    init_seen = list(src, loc, x, y, z, (src in world), (src in world.contents), opacity, marker)
    marker = list("screen initial")

/obj/screen/ordinary_obj
    parent_type = /obj

/datum/offmap_hud
    var/obj/screen/first
    var/obj/screen/second
    var/obj/screen/first_alias
    New()
        first = new /obj/screen()
        first_alias = last_screen
        world << "first returned"
        second = new /obj/screen(null)
        first.marker[1] = "first edit"
        world << "second returned"

/proc/test_screen_globals()
    fixture_hud = new
    hud_mob = new

/proc/test_screen_appearance()
    fixture_hud.first.icon = 'icons/sign.dmi'
    fixture_hud.first.screen_loc = "WEST,SOUTH to EAST,NORTH"
    fixture_hud.first.icon_state = "druggy"
    fixture_hud.first.layer = 17
    fixture_hud.first.plane = 15
    fixture_hud.first.mouse_opacity = 0

/proc/test_screen_hud_startup()
    test_screen_globals()
    test_screen_appearance()

/proc/test_screen_view(obj/screen/subject)
    after_screen_new = list(subject.icon, subject.screen_loc, subject.icon_state, subject.layer, subject.plane, subject.mouse_opacity)

/proc/test_screen_set_icon(obj/screen/subject, value)
    subject.icon = value

/proc/test_screen_appearance_field(obj/screen/subject, field, value)
    if(field == "icon_state")
        subject.icon_state = value
    if(field == "screen_loc")
        subject.screen_loc = value
    if(field == "layer")
        subject.layer = value
    if(field == "plane")
        subject.plane = value
    if(field == "mouse_opacity")
        subject.mouse_opacity = value

/proc/test_screen_loc_write()
    fixture_hud.first.loc = hud_mob

/proc/test_screen_place()
    var/obj/screen/other = new
    new /obj/screen(other)

/proc/test_screen_extra_arg()
    new /obj/screen(null, null)

/proc/test_screen_ordinary_obj()
    new /obj/screen/ordinary_obj

var/list/after_screen_new

/proc/test_screen_after(obj/screen/subject)
    after_screen_new = list(subject, subject.loc, subject.x, subject.y, subject.z, (subject in world), (subject in world.contents), subject.opacity, subject.marker[1])

/proc/test_screen_set_opacity(obj/screen/subject, value)
    subject.opacity = value

/proc/test_screen_one()
    last_screen = new /obj/screen()

/proc/test_screen_as_mob(mob/subject)
    after_screen_new = list(subject.client, (subject in world), (subject in world.contents))

var/rand_result = "untouched"

/proc/test_rand_bounds(low, high)
    rand_result = rand(low, high)

/proc/test_rand_master()
    var/generated = rand(1, 1e9)
    rand_seed(generated)
    rand_result = list(generated, rand(1, 9), rand(1, 1e9), rand(0, 16777215))

/proc/test_rand_hud()
    rand_result = "[rand(1,9)] moderate"

/proc/test_rand_zero()
    rand_result = rand()

/proc/test_rand_one(high)
    rand_result = rand(high)

/proc/test_rand_named(low, high)
    rand_result = rand(L = low, H = high)

/proc/test_rand_seed(value)
    rand_seed(value)

/proc/test_rand_seed_named(value)
    rand_seed(Seed = value)

/proc/test_rand_override()
    rand_result = 37
    return 37

var/obj/screen/mask_first
var/obj/screen/mask_twin
var/obj/screen/mask_alias
var/mask_kind = /obj/screen/fixture_mask

/obj/screen/fixture_range
    screen_loc = "WEST+2,SOUTH+2 to WEST+4,NORTH-2"
    var/constructor_location
    New()
        ..()
        constructor_location = screen_loc

/obj/screen/fixture_range/inherited

/proc/test_screen_range_pair()
    mask_first = new /obj/screen/fixture_range/inherited()
    mask_alias = mask_first
    mask_twin = new /obj/screen/fixture_range/inherited(null)

/proc/test_screen_range_read(obj/screen/subject)
    after_screen_new = subject.screen_loc

/proc/test_screen_range_budget(obj/screen/subject, padding, value)
    splittext(padding, ",")
    subject.screen_loc = value

/obj/screen/fixture_mask
    name = "gas mask"
    icon = 'icons/sign.dmi'
    icon_state = "blank"
    screen_loc = "WEST,SOUTH to EAST,NORTH"
    layer = 17.1
    mouse_opacity = 0

/obj/screen/fixture_mask/deep
    icon_state = "deep"

/obj/screen/fixture_mask/middle
    New()
        world << "middle enter"
        ..()
        world << "middle exit"

/obj/screen/fixture_mask/middle/child
    New(ignored)
        world << "child enter"
        if(screen_mode == "plain method")
            ordinary_slots()
        ..()
        world << "child exit"

    proc/ordinary_slots(a, b, c, d, e)
        return

/obj/screen/fixture_mask/middle/inherited

/obj/screen/fixture_mask/middle/skip
    New()
        world << "skip"

/obj/screen/fixture_mask/own_init
    marker = list("middle")
    var/list/middle_marks = list(list("middle"))

/obj/screen/fixture_mask/own_init/leaf
    marker = list("leaf")
    var/list/leaf_marks = list(list("leaf"))

/obj/screen/fixture_mask/invalid_init
    var/datum/storage_only/nested = new()

/obj/screen/fixture_mask/null_name
    name = null

/proc/test_mask_pair()
    mask_first = new /obj/screen/fixture_mask()
    mask_twin = new /obj/screen/fixture_mask(null)
    var/kind = /datum/mask_alias
    mask_alias = new kind()
    mask_first.marker[1] = "edited"
    mask_first.icon_state = "gasmask"
    mask_first.layer = 17

/proc/test_mask_kind()
    mask_first = new mask_kind()

/proc/test_mask_lists()
    var/obj/screen/fixture_mask/own_init/leaf/a = new
    var/obj/screen/fixture_mask/own_init/leaf/b = new(null)
    mask_first = a
    mask_twin = b
    a.marker[1] = "edited"
    var/list/middle_inner = a.middle_marks[1]
    var/list/leaf_inner = a.leaf_marks[1]
    middle_inner[1] = "edited middle"
    leaf_inner[1] = "edited leaf"

/proc/test_mask_name(obj/screen/subject)
    after_screen_new = subject.name

/proc/test_mask_set_name(obj/screen/subject, value)
    subject.name = value

var/obj/screen/fixture_update/update_first
var/obj/screen/fixture_update/update_second
var/update_label
var/update_rounds = 2
var/second_update_rounds = 1
var/update_delay = 0.2
var/second_update_delay = 0.2
var/update_mode
var/list/update_capture

/obj/screen/fixture_update
    var/list/shared = list("initial")
    New()
        ..()
        if(update_mode == "foreign")
            if(update_label == "B")
                update_first.schedule_update("foreign", 1)
            return
        if(update_mode == "global")
            global_update(src)
            return
        if(update_mode == "nested helper")
            indirect_update()
            return
        schedule_update(update_label, update_rounds)
        world << "New returned [update_label]"

    proc/indirect_update()
        schedule_update("indirect", 1)

    proc/schedule_update(label, rounds)
        if(update_mode == "sleep")
            sleep(1)
        if(update_mode == "nested object")
            new /datum/storage_only
        var/local = "captured"
        var/list/alias = shared
        . = "frame result"
        spawn(update_delay)
            update_capture = list(src, usr, label, rounds, local, alias, alias[1], ., world.time)
            world << "wake [label] [rounds]"
            if(rounds > 1)
                if(update_mode == "callback fanout")
                    schedule_update("allowed", 1)
                    schedule_update("extra", 1)
                else if(update_mode == "callback sleep")
                    detached_update()
                else if(update_mode == "callback nested")
                    new /datum/storage_only
                else if(update_mode == "callback global")
                    global_update(src)
                else if(update_mode == "callback foreign")
                    update_second.schedule_update("other receiver", 1)
                else
                    schedule_update(label, rounds - 1)
        local = "edited binding"
        alias[1] = "shared edit"
        rounds = "edited count"
        label = "edited argument"
        . = "later result"

    proc/detached_update()
        set waitfor = FALSE
        sleep(1)

/proc/test_update_one()
    update_label = "A"
    update_first = new /obj/screen/fixture_update()

/proc/global_update(obj/screen/fixture_update/subject)
    subject.schedule_update("global", 1)

/proc/test_update_screens()
    update_label = "A"
    update_first = new /obj/screen/fixture_update()
    update_label = "B"
    update_rounds = second_update_rounds
    update_delay = second_update_delay
    update_second = new /obj/screen/fixture_update(null)
    world << "caller returned"

/proc/test_update_screen_fault()
    test_update_screens()
    test_world_tick_usage()

var/increment_result = "untouched"
var/increment_source = 1
var/increment_limit = 4
var/increment_last

/proc/test_increment_values(value)
    var/post_local = value
    var/pre_local = value
    var/post = post_local++
    var/pre = ++pre_local
    increment_result = list(post, post_local, pre, pre_local)

/proc/test_increment_order(value)
    var/x = value
    increment_result = list(++x, x, x++, x)

/proc/test_increment_loop(first, last)
    var/i
    for(i = first, i <= last, i++)
        increment_last = i
    increment_result = i

/proc/test_increment_globals()
    test_increment_loop(increment_source, increment_limit)

/proc/test_increment_argument(value)
    increment_result = ++value

/proc/test_increment_global()
    increment_result = increment_source++

/proc/test_increment_field(datum/storage_only/subject)
    increment_result = subject.scalar++

/proc/test_increment_index(list/subject)
    increment_result = ++subject[1]

var/proc_value_result = "untouched"
var/proc_value_saved
var/proc_value_calls = 0

/proc/proc_value_cmp(a, b)
    proc_value_calls += 1
    return a - b

/proc/proc_value_other(a, b)
    proc_value_calls += 1
    return b - a

/datum/storage_only/proc/proc_value_cmp(a, b)
    return b - a

/proc/proc_value_echo(value)
    return value

/proc/test_proc_value_push()
    proc_value_saved = /proc/proc_value_cmp

/proc/test_proc_value_storage(datum/storage_only/subject)
    var/comparator = /proc/proc_value_cmp
    var/list/box = list(proc_value_echo(comparator))
    subject.nullable = box[1]
    proc_value_saved = subject.nullable

/proc/test_proc_value_compare(value)
    var/same = /proc/proc_value_cmp
    var/other = /proc/proc_value_other
    proc_value_result = list(value == same, value == other, value == "/proc/proc_value_cmp", value == null, !!value)

/proc/test_proc_value_keys()
    var/list/keys = list()
    keys[/proc/proc_value_cmp] = "global"
    keys["/proc/proc_value_cmp"] = "text"
    keys[/proc/proc_value_other] = "other"
    proc_value_result = list(keys.len, keys[proc_value_saved], keys["/proc/proc_value_cmp"], keys[/proc/proc_value_other])

/proc/test_proc_value_foreach()
    var/list/seen = list(null, null, null)
    var/list/items = list(proc_value_saved, "between", proc_value_saved)
    var/slot
    for(var/item in items)
        seen[++slot] = item
    proc_value_result = seen

/proc/test_proc_value_member()
    proc_value_result = /datum/storage_only/proc/proc_value_cmp

/proc/test_proc_value_format()
    proc_value_result = "[proc_value_saved]"

/proc/test_proc_value_call()
    proc_value_result = call(proc_value_saved)(3, 1)

/proc/proc_value_short_sort(list/items, comparator=/proc/proc_value_other)
    if(items && items.len >= 2)
        call(comparator)(items[1], items[2])
    return items

/proc/test_proc_value_sort(list/items)
    proc_value_result = proc_value_short_sort(items, /proc/proc_value_cmp)

var/list_len_result = "untouched"

/datum/fixture_timer
    var/list/bucket_list = list()
    proc/PreInit()
        bucket_list.len = 600

/proc/test_timer_preinit()
    var/datum/fixture_timer/timer = new
    var/list/buckets = timer.bucket_list
    timer.PreInit()
    list_len_result = list(buckets, timer.bucket_list)

/proc/test_list_len_set(list/target, value)
    list_len_result = (target.len = value)

/proc/test_list_len_discard(list/target, value)
    target.len = value
    list_len_result = target

/proc/test_list_len_reserve(list/target, value, slots)
    var/list/reserved[slots]
    if(reserved.len == slots)
        list_len_result = (target.len = value)

/proc/test_list_len_churn(list/target, large, small)
    target.len = large
    target.len = small
    list_len_result = (target.len = large)

/proc/test_list_len_snapshot(list/target, list/seen, new_length)
    var/slot
    for(var/value in target)
        seen[++slot] = value
        if(slot == 1)
            target.len = new_length
    list_len_result = slot
