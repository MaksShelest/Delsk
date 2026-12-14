extends SceneTree

# Берём модели из scripts/bake_world_skins.gd. Сохраняем оси суставов и направление взгляда.
const SOURCE := "res://skins/cozy"
const OUTPUT := "res://visual_packs/cartoon_refresh"

func _initialize() -> void:
	var count := 0
	for file in DirAccess.get_files_at(SOURCE):
		if not (file.begins_with("NPC_") and file.ends_with(".res")):
			continue
		var rig := (load(SOURCE.path_join(file)) as PackedScene).instantiate()
		var head := rig.find_child("Head", true, false) as Node3D
		head.scale *= Vector3(1.13, 1.08, 1.13)
		for joint in ["LeftArm", "RightArm", "LeftLeg", "RightLeg"]:
			var limb := rig.find_child(joint, true, false) as Node3D
			limb.scale *= Vector3(1.10, 1.0, 1.10)
		for part in rig.find_children("*", "MeshInstance3D", true, false):
			var mesh: Mesh = part.mesh.duplicate(true)
			for i in mesh.get_surface_count():
				var source := mesh.surface_get_material(i) as StandardMaterial3D
				if source == null:
					continue
				var matte := source.duplicate() as StandardMaterial3D
				var c := matte.albedo_color
				matte.albedo_color = Color.from_hsv(c.h, minf(c.s * 1.18, 0.88), c.v, c.a)
				matte.roughness = 0.93
				matte.metallic = 0
				matte.metallic_specular = 0.12
				matte.shading_mode = BaseMaterial3D.SHADING_MODE_PER_PIXEL
				mesh.surface_set_material(i, matte)
			part.mesh = mesh
		var packed := PackedScene.new()
		if packed.pack(rig) != OK or ResourceSaver.save(packed, OUTPUT.path_join(file), ResourceSaver.FLAG_COMPRESS | ResourceSaver.FLAG_BUNDLE_RESOURCES) != OK:
			quit(1)
			return
		rig.free()
		count += 1
	print("Baked ", count, " character rigs")
	quit(0 if count == 10 else 1)
