# 1- Camera Calibration



# 2- Window Model

Mac M1 screen
Width: 286,5 mm, 2560 pixel
Height: 179mm, 1600 pixel

In W window coordinate system (0,0,0) point is the middle of the screen
(x right, y up, z out of the screen, units mm; all corners lie on z = 0)
C1: Top left corner coordinate is (-143.25, 89.5, 0)
C2: Top right corner coordinate is (143.25, 89.5, 0)
C3: Bottom left corner coordinate is (-143.25, -89.5, 0)
C4: Bottom right corner coordinate is (143.25, -89.5, 0)

# 3- Unity Scene (WindowScene)

Units: 1 Unity unit = 1 mm.
Virtual world frame V = W with z flipped (Unity is left-handed):
x_V = x_W, y_V = y_W, z_V = -z_W. Behind the screen (z_W < 0) is +z in Unity.
Origin = screen centre.

## Eye Camera
Position (0, 0, -600), rotation (0, 0, 0) and never rotated.
Near clip 10, far clip 5000 (smallest far/near ratio that still holds the scene).
FOV 17 deg = 2 * atan(89.5 / 600); with the Game view at 16:10 the front ring
exactly fills the view (temporary check until the off-axis matrix exists).

## Tunnel (wireframe, 1 m deep)
Ring prefab = 4 cubes, 2 mm thick, centred on the screen edges:
- Top / Bottom: position (0, +-89.5, 0), scale (288.5, 2, 2)
  (286.5 + 2 so the corners close)
- Left / Right: position (+-143.25, 0, 0), scale (2, 179, 2)
Rings at z = 0, 200, 400, 600, 800, 1000.
Edges: 4 cubes at (+-143.25, +-89.5, 500), scale (2, 2, 1000).

## Ground grid
Texture: helper_tools/make_grid_texture.py -> Assets/Textures/grid.png
(256x256 black tile, 2 px white line on top and left edges, Wrap Mode Repeat).
Material: Grid, URP/Unlit, colour grey (150, 150, 150), tiling (10, 30).
Plane: position (0, -91, 1500), scale (100, 1, 300)
-> 1000 mm wide x 3000 mm deep, z = 0..3000, cells 100 x 100 mm.
y = -91 (1.5 mm below the screen bottom edge) avoids flicker with the bottom cubes.

## Materials
All URP/Unlit (colour independent of lighting): Grid, Red, Yellow, Blue.
