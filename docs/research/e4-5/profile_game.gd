extends SceneTree

# Только с отдельным XDG_DATA_HOME. Обычная партия через кнопки игрового меню.
func _initialize():
    run.call_deferred()

func run():
    var scene = load("res://Playfield.tscn").instantiate()
    root.add_child(scene)
    current_scene = scene
    await create_timer(1).timeout
    scene.find_child("OpenGameSettings", true, false).pressed.emit()
    await process_frame
    var mode = scene.find_child("ResourceMode", true, false)
    mode.select(3)
    mode.item_selected.emit(3)
    var workers = scene.find_child("WorkerLimit", true, false)
    workers.select(1)
    workers.item_selected.emit(1)
    scene.find_child("GameSettingsDialog", true, false).confirmed.emit()
    await process_frame
    scene.find_child("NewGameSetup", true, false).pressed.emit()
    await process_frame
    scene.find_child("NewWorldSeed", true, false).text = "42"
    scene.find_child("NpcCount", true, false).value = 3
    scene.find_child("StartGame", true, false).pressed.emit()
    await process_frame
    scene.find_child("Specialization_woodworking", true, false).pressed.emit()
    scene.find_child("ConfirmSpecialization", true, false).pressed.emit()
    await create_timer(65).timeout
    scene.call("OpenGameSettings")
    await process_frame
    scene.find_child("ResourceReport", true, false).pressed.emit()
    await process_frame
    scene.find_child("GameSettingsDialog", true, false).confirmed.emit()
    await process_frame
    scene.call("ExitGame")
