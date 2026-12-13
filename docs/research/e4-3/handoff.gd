extends SceneTree

func _initialize():
    launch.call_deferred()

func launch():
    var field = load("res://Playfield.tscn").instantiate()
    root.add_child(field)
    await process_frame
    await process_frame
    var lab = field.find_child("ResearchLabButton",true,false)
    if not lab:
        quit(2)
        return
    lab.pressed.emit()
    await process_frame
    var choices = field.find_child("ResearchLabChoices",true,false)
    if not choices:
        quit(3)
        return
    choices.confirmed.emit()
    await process_frame
    await process_frame
    if not field.find_child("ResearchLabLaunchStatus",true,false):
        quit(4)
        return
    print("GODOT_LAUNCH_STARTED")
    quit(0)
