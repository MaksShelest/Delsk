"""Три позы для пастбища Delsk. Запуск через Blender описан в README."""
import json
from math import copysign, cos, radians, sin, tau
from pathlib import Path
import sys

import bmesh
import bpy
from mathutils import Euler, Vector

X, Y, Z = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))
CREAM, PINK = 0xf6ebd6, 0xff9b9e


def oval(n, exponent=1):
    """От эллипса до мягкой прямоугольной формы."""
    def f(t):
        return copysign(abs(t) ** exponent, t)
    return [(f(cos(tau*i/n)), f(sin(tau*i/n))) for i in range(n)]


class Cow:
    def __init__(self, pose):
        self.pose = pose
        self.points, self.faces, self.paints = [], [], []
        self.rotation = Euler(tuple(map(radians, [
            (-4, -5, 0), (3, 34, 7), (8, -8, -34)
        ][pose]))).to_matrix()
        self.head_center = Vector([(2.95, 0, 4.12), (3.15, .12, 2.035), (2.9, -.42, 4.1)][pose])
        self.dark = [0x30303a, 0x473138, 0x372e29][pose]

    def head(self, v):
        return self.head_center + self.rotation @ v

    def loft(self, rings, paint, local=False):
        """Соседние сечения сшиваем четырёхугольниками, торцы закрываем."""
        n = len(rings[0])
        base = len(self.points)
        for row, ring in enumerate(rings):
            self.points.extend(self.head(v) if local else v for v in ring)
            self.paints.extend([paint] * n)
            if row:
                start = base + row*n
                for j in range(n):
                    a, b = start+j, start+(j+1) % n
                    self.faces.append((a-n, b-n, b, a))
        self.faces += [tuple(range(base+n-1, base-1, -1)), tuple(range(start, start+n))]

    def section(self, paint, n, profiles, u=X, v=Y, power=1, local=False):
        self.loft([[Vector(at) + u*(w*a) + v*(h*b) for a, b in oval(n, power)]
                   for at, w, h in profiles], paint, local)

    def trunk(self):
        # Круп, поясница, рёбра, плечи, подгрудок. Для наклона гнётся и шея.
        neck = ([(1.07, 2.95, 1.10, 1.32, .03), (1.55, 2.8, .91, 1.1, .32),
                 (2.05, 2.5, .84, 1.0, .45), (2.87, 2.03, .74, .82, .42)]
                if self.pose == 1 else
                [(1.03, 3.13, 1.12, 1.41, -.20), (1.5, 3.31, .98, 1.24, -.35),
                 (1.9, 3.54, .88, 1.08, -.4), (2.76, 3.94, .7, .82, -.4)])
        self.loft([[Vector((x+c*b, w*a, z+h*b)) for a, b in oval(16, .86)]
                   for x, z, w, h, c in [
                       (-4.65, 3.09, .43, .48, 0), (-4.49, 3.14, .91, 1.01, .02),
                       (-4.09, 3.17, 1.3, 1.36, 0), (-3.54, 3.16, 1.52, 1.53, -.05),
                       (-2.96, 3.09, 1.58, 1.56, 0), (-2.38, 3, 1.6, 1.54, 0),
                       (-1.72, 2.94, 1.62, 1.53, 0), (-1, 2.94, 1.56, 1.52, 0),
                       (-.35, 3, 1.44, 1.52, 0), (.22, 3.05, 1.38, 1.55, 0),
                       (.66, 3.06, 1.27, 1.53, 0), *neck]], "coat")
        for side in (-1, 1):
            for hind in (True, False):
                self.leg(side, hind)
        # Вымя с плавным переходом от брюха.
        self.section(0xee9a93, 10, [((-2.64, 0, 1.03), .32, .36),
                                    ((-2.6, 0, 1.15), .64, .58),
                                    ((-2.68, 0, 1.44), .82, .71),
                                    ((-2.76, 0, 1.93), .8, .64)])
        for i in (-1, 1):
            for j in (-1, 1):
                self.section(0xde827c, 5, [((-2.6+.26*i, .27*j, .82), .07, .07),
                                             ((-2.6+.25*i, .26*j, 1.17), .12, .12)])

    def leg(self, side, hind):
        x, y = (-3.55 if hind else .36), .86*side
        step = side * (-.22 if hind else (.36 if self.pose == 1 else .13))
        hock = -.24 if hind else .11
        self.section("coat", 8, [
            ((x+step, y, .28), .26, .235), ((x+step-.06, y, .64), .25, .23),
            ((x+step*.73+hock, y, 1.17), .32, .282),
            ((x+step*.44+hock*.77, y, 1.42), .34, .31),
            ((x+step*.22, y, 1.99), .53, .41),
            ((x, y*.87, 2.78), .69 if hind else .59, .54)], power=.88)
        # Широкая подошва, выемка между пальцами и пятка за путовым суставом.
        self.loft([[Vector((x+step+dx+u*w, y+v*h, z))
                    for u, v in [(.79, 0), (1, .34), (.77, .87), (-.18, 1),
                                 (-.9, .68), (-1, 0), (-.9, -.68), (-.18, -1),
                                 (.77, -.87), (1, -.34)]]
                   for z, dx, w, h in [(0, .056, .38, .32), (.18, .066, .405, .354),
                                        (.39, -.02, .309, .288)]], 0x514249)

    def collar(self):
        if self.pose == 1:
            return
        self.loft([[Vector((x+c*b, w*a, z+h*b)) for a, b in oval(16, .86)]
                   for x, z, w, h, c in [
                       (1.14, 3.17, 1.15, 1.428, -.235), (1.397, 3.27, 1.068, 1.342, -.32)
                   ]], 0xc93732 if self.pose == 0 else 0x378684)
        self.section(0xf2a128, 8, [
            ((1.694, 0, 1.51), .238, .296), ((1.682, 0, 1.59), .228, .276),
            ((1.663, 0, 1.69), .17, .216), ((1.632, 0, 1.93), .143, .166),
            ((1.623, 0, 2.019), .099, .10)], power=.78)

    def tail(self):
        s = 1 if self.pose == 1 else -1
        self.section(0xe7d9ba, 6, [
            ((-4.05, 0, 4.13), .18, .17), ((-4.59, .04*s, 3.92), .16, .14),
            ((-4.85, .13*s, 3.45), .107, .104), ((-4.91, .37*s, 2.72), .085, .09),
            ((-4.88, .78*s, 2.27), .087, .09), ((-4.75, 1.20*s, 2.066), .103, .10)])
        self.section(self.dark, 7, [
            ((-4.78, 1.1*s, 2.132), .09, .09), ((-4.74, 1.35*s, 2.01), .20, .24),
            ((-4.70, 1.62*s, 1.74), .235, .28), ((-4.57, 1.75*s, 1.467), .167, .162), ((-4.45, 1.8*s, 1.279), .045, .05)])

    def face(self):
        self.section("face", 16, [
            ((.27, 0, -1.32), .52, .66), ((.26, 0, -1.19), .92, .99),
            ((.16, 0, -.77), 1.16, 1.21), ((.01, 0, -.22), 1.29, 1.34),
            ((-.08, 0, .37), 1.33, 1.43), ((-.12, 0, .87), 1.26, 1.39),
            ((-.15, 0, 1.23), .99, 1.13), ((-.14, 0, 1.41), .55, .66)],
            power=.81, local=True)
        self.section(0xe48082, 12, [
            ((1.24, 0, -1.262), .29, .55), ((1.29, 0, -1.179), .51, .79),
            ((1.19, 0, -.88), .51, .8)], power=.75, local=True)
        self.section(PINK, 16, [
            ((1.24, 0, -1.124), .4, .58), ((1.24, 0, -1.02), .683, .981),
            ((1.27, 0, -.74), .801, 1.18), ((1.21, 0, -.42), .792, 1.173),
            ((1.18, 0, -.167), .656, .979), ((1.16, 0, -.09), .41, .61)],
            power=.78, local=True)
        for s in (-1, 1):
            self.ear(s)
            self.eye(s)
            self.horn(s)
            center = Vector((1.90, .57*s, -.44))
            self.section(0x863e49, 9, [(center, .131, .146), (center+.077*X, .096, .112)],
                         Y*s-.22*X, Z-.32*X+.18*Y*s, local=True)
        for i in (-1, 0, 1):
            self.section([0xe5b786, 0xf6d9a3, 0xeecf94][i+1], 8, [
                ((-.03, i*.31, 1.252), .29, .21), ((.404+i*.067, i*.299, 1.399-.07*i*i), .324, .176),
                ((.906-i*.022, i*.34-.097, 1.218-.105*i*i), .248, .179),
                ((1.19-.11*i*i, i*.33-.183, .732+.12*i*i-.106*i), .031, .048)],
                Y, Z+.72*X, power=.9, local=True)

    def eye(self, s):
        n = Vector((.9, .423*s, .119)).normalized()
        u = Vector((-n.y, n.x, 0)).normalized()
        v = n.cross(u)
        at = Vector((1.092, s*.754, .36))

        def rim(paint, center, sizes, count=12):
            self.section(paint, count, [(center+n*d, w, h) for d, w, h in sizes],
                         u, v, local=True)

        rim(0xfff6e3, at, [(-.089, .209, .282), (.046, .283, .358), (.093, .262, .328)])
        pupil = at-u*(s*.022)
        rim(0x291e28, pupil, [(.082, .246, .303), (.127, .213, .278), (.154, .138, .171)])
        rim(0xffffff, pupil-u*.077+v*.112, [(.126, .088, .09), (.162, .086, .088)], 9)
        # Плавная дуга верхнего века, слегка опущенная у внешнего края глаза.
        self.section(0x312128, 6, [
            (at+u*(s*a)+v*b+n*c, .072, h)
            for a, b, c, h in [(-.26, .116, .03, .014), (-.164, .277, .07, .033),
                               (.01, .323, .097, .058), (.167, .263, .075, .057),
                               (.273, .128, .039, .05), (.31, -.016, -.013, .018)]], n, v, local=True)

    def horn(self, s):
        self.section(0xf8cf8c, 8, [
            ((-.35, .78*s, .92), .302, .259), ((-.38, .94*s, 1.46), .24, .239),
            ((-.37, 1.09*s, 1.72), .169, .171), ((-.30, 1.127*s, 1.98), .083, .10),
            ((-.224, 1.092*s, 2.09), .024, .031)], local=True)

    def ear(self, s):
        rise = .12*s if self.pose == 2 else -.113*s
        # Ухо выгнуто чашей к зрителю и чуть вверх.
        u, v = X+.58*Z, Z-.58*X
        self.section(self.dark, 10, [
            ((-.35, 1.04*s, .663), .136, .214), ((-.28, 1.56*s, .86), .218, .35),
            ((-.223, 1.985*s, .9+rise), .193, .365), ((-.175, 2.29*s, .826+rise), .13, .253),
            ((-.122, 2.486*s, .78+rise), .038, .034)], u, v, local=True)
        self.section(0xf18687, 8, [
            ((-.095, 1.452*s, .953), .038, .093), ((-.058, 1.86*s, .998+rise), .06, .239),
            ((-.024, 2.144*s, .941+rise), .052, .17), ((-.035, 2.34*s, .877+rise), .015, .034)],
            u, v, local=True)

    def spots(self, v, face):
        if face:
            x, y, z = self.rotation.transposed() @ (v-self.head_center)
            blaze = .39 + cos(4*z)*.138
            return [max(-y-blaze, y-1.04), abs(y)-blaze, max(y-.475, -y-1.13)][self.pose] + .12*sin(x*3)
        x, y, z = v
        patches = [
            [(-3.87, -.36, 4, 1.14, 2, 1.36), (-2.63, -1.31, 3.74, .87, .87, .67),
             (.32, .72, 4.23, 1.31, 1.60, 1.47), (-.49, -1.12, 3.36, .917, .7, 1.09),
             (-2.37, 1.58, 2.96, .65, .71, .90)],
            [(-3.42, 1.059, 3.29, 1.079, 1.4, 1.67), (-2.11, -.37, 3.84, 1.299, 1.49, 1.255),
             (-1.22, -1.34, 3.23, 1.25, .95, .959), (1.1, 0, 3.50, .81, 1.84, 1.59),
             (-3.52, -.86, 2.75, .77, .97, .912)],
            [(-1.91, .27, 4.14, 1.93, 1.53, 1.37), (-3.28, -.9, 3.18, .99, 1.13, 1.62),
             (-1.75, -1.43, 3.69, .94, .99, .74), (.61, -.67, 3.30, 1.04, 1.11, 1.43),
             (.30, 1.10, 3.29, .66, .72, .81)]
        ][self.pose]
        return max(1 - ((x-a)/w)**2 - ((y-b)/d)**2 - ((z-c)/h)**2
                   for a, b, c, w, d, h in patches) + sin(5*x+3*y)*cos(3*z)*.184

    def bake(self):
        self.trunk()
        self.collar()
        self.tail()
        self.face()
        mesh = bpy.data.meshes.new("Cow")
        mesh.from_pydata(self.points, [], self.faces)
        bm = bmesh.new()
        bm.from_mesh(mesh)
        bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
        bm.to_mesh(mesh)
        bm.free()
        mesh.calc_loop_triangles()
        assert min(v.co.z for v in mesh.vertices) == 0, "Проверить копыта и морду"
        return self.paint(mesh)

    def paint(self, mesh):
        # Разрез по границе окраса. Новые вершины лежат на исходной поверхности.
        # Граница общая для двух цветов, нормаль вдоль контура непрерывна.
        out, index, vertices = [], [], {}
        width = max(v.co.x for v in mesh.vertices) - min(v.co.x for v in mesh.vertices)
        midpoint = max(v.co.x for v in mesh.vertices) - width * .5
        scale = .52/width

        def point(v, n, col):
            shade = min(1, .89 + v.z*.028)
            rgb = tuple(round(((col >> offset) & 255)*shade) for offset in (16, 8, 0))
            at = (v - X*midpoint)*scale
            key = tuple(round(t, 6) for t in (*at, *n)) + rgb
            if key not in vertices:
                vertices[key] = len(out)
                out.append(key)
            return vertices[key]

        for tri in mesh.loop_triangles:
            paint = self.paints[tri.vertices[0]]
            verts = [mesh.vertices[v] for v in tri.vertices]
            if isinstance(paint, int):
                index.extend(point(v.co, v.normal, paint) for v in verts)
                continue
            values = [self.spots(v.co, paint == "face") for v in verts]
            for dark, color in [(True, self.dark), (False, CREAM)]:
                ids = []
                for i, v in enumerate(verts):
                    a, b = values[i-1], values[i]
                    if (a > 0) != (b > 0):
                        t = a/(a-b)
                        prev = verts[i-1]
                        ids.append(point(prev.co.lerp(v.co, t), prev.normal.lerp(v.normal, t).normalized(), color))
                    if (b > 0) == dark:
                        ids.append(point(v.co, v.normal, color))
                for i in range(2, len(ids)):
                    index.extend([ids[0], ids[i-1], ids[i]])
        return dict(vertices=out, indices=index)


if __name__ == "__main__":
    path = Path(sys.argv[sys.argv.index("--") + 1])
    path.write_text(json.dumps([Cow(i).bake() for i in range(3)]), encoding="utf-8")
