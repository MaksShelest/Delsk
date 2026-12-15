extends SceneTree

# Меняем оси Blender Z вверх → Godot Y вверх и направление обхода.
func _initialize() -> void:
    var data = JSON.parse_string(FileAccess.get_file_as_string(OS.get_cmdline_user_args()[0]))
    for i in range(3):
        var positions := PackedVector3Array()
        var normals := PackedVector3Array()
        var colors := PackedColorArray()
        for v in data[i].vertices:
            positions.append(Vector3(v[0], v[2], -v[1]))
            normals.append(Vector3(v[3], v[5], -v[4]))
            colors.append(Color8(v[6], v[7], v[8]))
        var indices := PackedInt32Array(data[i].indices)
        indices.reverse()
        var arrays := []
        arrays.resize(Mesh.ARRAY_MAX)
        arrays[Mesh.ARRAY_VERTEX] = positions
        arrays[Mesh.ARRAY_NORMAL] = normals
        arrays[Mesh.ARRAY_COLOR] = colors
        arrays[Mesh.ARRAY_INDEX] = indices
        # Дальние виды остаются частью той же индексированной поверхности.
        # Останавливаем упрощение до потери ног и силуэта головы.
        var importer := ImporterMesh.new()
        importer.add_surface(Mesh.PRIMITIVE_TRIANGLES, arrays)
        importer.generate_lods(25.0, 60.0, [])
        var lods := {}
        for j in range(importer.get_surface_lod_count(0)):
            var reduced := importer.get_surface_lod_indices(0, j)
            if reduced.size() >= 3 * 400:
                lods[importer.get_surface_lod_size(0, j)] = reduced
        if lods.is_empty():
            push_error("Не удалось построить дальние виды")
            quit(1)
            return
        var mesh := ArrayMesh.new()
        mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arrays, [], lods)
        var file := "res://visual_packs/cartoon_2/Cow%d.res" % i
        print(file, ": ", positions.size(), " / ", indices.size()/3, " ", mesh.get_aabb())
        if ResourceSaver.save(mesh, file, ResourceSaver.FLAG_COMPRESS) != OK:
            quit(1)
            return
    quit()
