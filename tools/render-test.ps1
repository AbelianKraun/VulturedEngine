# Renders named Sandbox scenes in deterministic mode, reads each frame back from the swapchain, and compares it
# with the reference PNG in tests/render-references/. Fails (exit 1) when a scene is missing a reference, fails
# the comparison, or the app reports validation errors. -Update writes the references instead of comparing.
# One Sandbox plays all the tests, one after another. A test that fails there runs again in a process of its own: when it
# passes alone, something of the tests before it stayed behind, and the report names it as a state leak.
# Comparison limits and the references' dependence on the GPU are explained in the README ("Render tests").
param(
    # Scenes to run; default all. Names are the keys of $scenes below.
    [string[]]$Scene,
    # Rewrite the reference images from this run.
    [switch]$Update,
    # A pixel differs when a colour channel is off by more than this (0-255).
    [int]$Threshold = 8,
    # Largest fraction of differing pixels that still passes.
    [double]$MaxFraction = 0.002,
    # Lowest PSNR in dB that still passes.
    [double]$MinPsnr = 35,
    # Starts a Sandbox for every test instead of playing all of them in one, which takes many times as long.
    # -Update always does, so that a reference holds what a new process draws.
    [switch]$Separate,
    # Extra Sandbox arguments for every scene, e.g. '--exposure','1.3' to check the test notices a change.
    [string[]]$ExtraArgs = @(),
    # Where the fresh renders and difference images go.
    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) 'vultured-render-test')
)
$ErrorActionPreference = 'Stop'
# GUI tests share one desktop: concurrent runs (e.g. parallel agents) would steal each other's focus and screen.
try { $guiLock = [Threading.Mutex]::new($false, 'Global\VulturedGuiTest') }
catch [UnauthorizedAccessException] { $guiLock = [Threading.Mutex]::new($false, 'Local\VulturedGuiTest') }
try { $null = $guiLock.WaitOne() } catch [System.Threading.AbandonedMutexException] {}

try {
    $root = Split-Path $PSScriptRoot -Parent
    $exe = Join-Path $root 'samples\Sandbox\bin\Debug\net11.0\Sandbox.exe'
    $compare = Join-Path $root 'tools\RenderCompare\bin\Debug\net11.0\RenderCompare.dll'
    $references = Join-Path $root 'tests\render-references'
    foreach ($file in $exe, $compare) {
        if (-not (Test-Path $file)) { throw "Missing ${file}: run 'dotnet build' first." }
    }

    # One entry per Sandbox scene (samples/Sandbox/Scenes), plus variants that press keys or aim the post scene at the sun.
    $scenes = [ordered]@{
        'showcase'    = @('--scene', 'showcase', '--frames', '120')
        'materials'   = @('--scene', 'materials', '--frames', '75',
            '--input-script', '"wait 0.1;key M down;wait 0.1;key M up;wait 0.1;key M down;wait 0.1;key M up"')
        'materials-studio' = @('--scene', 'materials', '--frames', '60',
            '--input-script', '"wait 0.1;key Number5 down;wait 0.1;key Number5 up"')
        'materials-crt' = @('--scene', 'materials', '--frames', '75',
            '--input-script', '"wait 0.1;key Number4 down;wait 0.1;key Number4 up;wait 0.1;key C down;wait 0.1;key C up"')
        # 6 flies to the texture mapping yard, U tiles and turns the wall, J twice puts the rocks on the mesh's UVs and
        # then projects along the world axes (checked in the log below).
        'materials-mapping' = @('--scene', 'materials', '--frames', '90',
            '--input-script', '"wait 0.1;key Number6 down;wait 0.1;key Number6 up;key U down;wait 0.1;key U up;key J down;wait 0.1;key J up;wait 0.1;key J down;wait 0.1;key J up"')
        # 7 flies to the material instances and V changes their parent, which the instances and overrides keep their own
        # values over (checked in the log below).
        'materials-instances' = @('--scene', 'materials', '--frames', '90',
            '--input-script', '"wait 0.1;key Number7 down;wait 0.1;key Number7 up;wait 0.1;key V down;wait 0.1;key V up"')
        # 8 flies to the imported model and V shows its first variant (checked in the log below).
        'materials-import' = @('--scene', 'materials', '--frames', '90',
            '--input-script', '"wait 0.1;key Number8 down;wait 0.1;key Number8 up;wait 0.1;key V down;wait 0.1;key V up"')
        # 9 flies to the shader assets and E changes two of their materials, which the instance and the node keep their own
        # values over (checked in the log below).
        'materials-shaders' = @('--scene', 'materials', '--frames', '90',
            '--input-script', '"wait 0.1;key Number9 down;wait 0.1;key Number9 up;wait 0.1;key E down;wait 0.1;key E up"')
        # T flies to the glass that crosses, sorted by its centres; O averages it per pixel (checked in the log below).
        'materials-glass' = @('--scene', 'materials', '--frames', '90',
            '--input-script', '"wait 0.1;key T down;wait 0.1;key T up"')
        'materials-glass-weighted' = @('--scene', 'materials', '--frames', '90',
            '--input-script', '"wait 0.1;key T down;wait 0.1;key T up;wait 0.1;key O down;wait 0.1;key O up"')
        'surfaces' = @('--scene', 'surfaces', '--frames', '90',
            '--input-script', '"wait 0.1;key F down;wait 0.1;key F up"')
        'surfaces-heatmap' = @('--scene', 'surfaces', '--frames', '60',
            '--input-script', '"wait 0.1;key T down;wait 0.1;key T up;wait 0.1;key H down;wait 0.1;key H up"')
        # P flies to the Dynamic layers bay; 3 and K pick blue paint, a held click paints the car under the pointer (the
        # window centre in deterministic mode), then 1 and A sweep a wash across the car (checked in the log below).
        'surfaces-layers' = @('--scene', 'surfaces', '--frames', '150',
            '--input-script', '"wait 0.1;key P down;wait 0.05;key P up;key Number3 down;wait 0.05;key Number3 up;key K down;wait 0.05;key K up;button Left down;wait 0.5;button Left up;key Number1 down;wait 0.05;key Number1 up;key A down;wait 0.05;key A up"')
        # L flies to the row of one model at seven distances, each with the level of detail its size asks for (checked in the
        # log below).
        'surfaces-lods' = @('--scene', 'surfaces', '--frames', '90',
            '--input-script', '"wait 0.1;key L down;wait 0.05;key L up"')
        # B lowers the bias of the scene, so the models take simpler levels, and V colours them by level.
        'surfaces-lods-bias' = @('--scene', 'surfaces', '--frames', '90',
            '--input-script', '"wait 0.1;key L down;wait 0.05;key L up;wait 0.2;key B down;wait 0.05;key B up;wait 0.1;key V down;wait 0.05;key V up"')
        # G flies to the texture hall, whose twelve pictures get 20 MiB: the nearest are sharp and the last ones are not (checked
        # in the log below).
        'surfaces-textures' = @('--scene', 'surfaces', '--frames', '90',
            '--input-script', '"wait 0.1;key G down;wait 0.05;key G up"')
        # B lowers the memory to 6 MiB, O asks for all of the last picture, J jumps to the far end and V colours by level.
        'surfaces-textures-budget' = @('--scene', 'surfaces', '--frames', '120',
            '--input-script', '"wait 0.1;key G down;wait 0.05;key G up;wait 0.1;key B down;wait 0.05;key B up;wait 0.1;key O down;wait 0.05;key O up;wait 0.1;key J down;wait 0.05;key J up;wait 0.1;key V down;wait 0.05;key V up"')
        # F widens the cinema projector from its Behaviour (checked in the log below).
        'lighting'    = @('--scene', 'lighting', '--frames', '90',
            '--input-script', '"wait 0.1;key F down;wait 0.1;key F up"')
        # G hides just the soft box, the first light in the batch. The three following planes must still draw.
        'lighting-plane' = @('--scene', 'lighting', '--frames', '300', '--input-script',
            '"wait 0.1;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key G down;wait 0.1;key G up"')
        # N switches to daylight, five V presses reach the sun-shadow yard.
        'lighting-day' = @('--scene', 'lighting', '--frames', '60', '--input-script',
            '"wait 0.1;key N down;wait 0.05;key N up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up"')
        # Six V presses reach the studio with the shadowed spot and area light.
        'lighting-soft-shadows' = @('--scene', 'lighting', '--frames', '60', '--input-script',
            '"wait 0.1;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up"')
        # O has the Behaviour set the softness of both lights to zero (checked in the log below).
        'lighting-hard-shadows' = @('--scene', 'lighting', '--frames', '60', '--input-script',
            '"wait 0.1;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key O down;wait 0.05;key O up"')
        # Seven V presses reach the light profile corridor.
        'lighting-profiles' = @('--scene', 'lighting', '--frames', '60', '--input-script',
            '"wait 0.1;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up"')
        # 8 swaps the characters' light channels and 9 shifts the lamps' profiles (checked in the log below).
        'lighting-profiles-changed' = @('--scene', 'lighting', '--frames', '75', '--input-script',
            '"wait 0.1;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key V down;wait 0.05;key V up;key Number8 down;wait 0.05;key Number8 up;key Number9 down;wait 0.05;key Number9 up"')
        # 6 flies to the light beams: a spot through a barred window and a lamp behind a pillar, both shadowed in the fog.
        'lighting-beams' = @('--scene', 'lighting', '--frames', '90', '--input-script',
            '"wait 0.1;key Number6 down;wait 0.05;key Number6 up"')
        # 7 raises the beam quality, 0 puts a cookie in the window light, Comma has the fog scatter three times as much of it and
        # Z adds six shadowed spots (checked in the log below).
        'lighting-beams-changed' = @('--scene', 'lighting', '--frames', '90', '--input-script',
            '"wait 0.1;key Number6 down;wait 0.05;key Number6 up;key Number7 down;wait 0.05;key Number7 up;key Number0 down;wait 0.05;key Number0 up;key Comma down;wait 0.05;key Comma up;key Z down;wait 0.05;key Z up"')
        # Four U presses have the Behaviour step to the normals (checked in the log below); X adds a corner view that stays lit.
        'lighting-normals' = @('--scene', 'lighting', '--frames', '60', '--input-script',
            '"wait 0.1;key U down;wait 0.05;key U up;wait 0.05;key U down;wait 0.05;key U up;wait 0.05;key U down;wait 0.05;key U up;wait 0.05;key U down;wait 0.05;key U up;wait 0.05;key X down;wait 0.05;key X up"')
        # The other debug views are asked for on the command line.
        'lighting-light-complexity' = @('--scene', 'lighting', '--frames', '60', '--debug-view', 'light-complexity')
        'lighting-cascades' = @('--scene', 'lighting', '--frames', '60', '--debug-view', 'shadow-cascades',
            '--input-script', '"wait 0.1;key N down;wait 0.05;key N up"')
        'materials-unlit' = @('--scene', 'materials', '--frames', '60', '--debug-view', 'unlit')
        'materials-wireframe' = @('--scene', 'materials', '--frames', '60', '--debug-view', 'lit-wireframe')
        'materials-mips' = @('--scene', 'materials', '--frames', '60', '--debug-view', 'mip-level')
        'post-motion' = @('--scene', 'post', '--frames', '90', '--debug-view', 'motion-vectors')
        'post-overdraw' = @('--scene', 'post', '--frames', '90', '--debug-view', 'overdraw')
        'reflections' = @('--scene', 'reflections', '--frames', '120')
        # X enters the rooms of the Reflection probes; J turns their box projection off, and in the last run K hides the
        # probes, which shows the sky indoors (checked in the log below).
        'reflections-probes' = @('--scene', 'reflections', '--frames', '90',
            '--input-script', '"wait 0.1;key X down;wait 0.1;key X up"')
        'reflections-probes-flat' = @('--scene', 'reflections', '--frames', '90',
            '--input-script', '"wait 0.1;key X down;wait 0.1;key X up;wait 0.1;key J down;wait 0.1;key J up"')
        'reflections-probes-off' = @('--scene', 'reflections', '--frames', '90',
            '--input-script', '"wait 0.1;key X down;wait 0.1;key X up;wait 0.1;key K down;wait 0.1;key K up"')
        'terrain'     = @('--scene', 'terrain', '--frames', '120')
        # 2 flies to the tunnel: nine materials on the hillside and a ball that rolls in through the hole (checked in the
        # log below).
        'terrain-tunnel' = @('--scene', 'terrain', '--frames', '180', '--input-script', '"wait 0.1;key Number2 down;wait 0.1;key Number2 up"')
        # H fills the hole and M repaints the hillside from the Behaviour (both checked in the log below).
        'terrain-tunnel-changed' = @('--scene', 'terrain', '--frames', '150',
            '--input-script', '"wait 0.1;key Number2 down;wait 0.1;key Number2 up;wait 0.1;key H down;wait 0.1;key H up;wait 0.1;key M down;wait 0.1;key M up"')
        # N covers the terrain with all sixteen layers.
        'terrain-layers' = @('--scene', 'terrain', '--frames', '90',
            '--input-script', '"wait 0.1;key Number2 down;wait 0.1;key Number2 up;wait 0.1;key N down;wait 0.1;key N up"')
        # 3 flies to the ground that a Behaviour digs and raises, with a ball that rolls into the crater (checked in the
        # log below).
        'terrain-sculpt' = @('--scene', 'terrain', '--frames', '300', '--input-script', '"wait 0.1;key Number3 down;wait 0.1;key Number3 up"')
        # J takes the digging back and presses a relief into the ground.
        'terrain-sculpt-stamp' = @('--scene', 'terrain', '--frames', '120',
            '--input-script', '"wait 0.1;key Number3 down;wait 0.1;key Number3 up;wait 0.8;key J down;wait 0.1;key J up"')
        # 4 lays a road and a river over the hills on terrain layers and moves a point of the road (checked in the log below).
        'terrain-roads' = @('--scene', 'terrain', '--frames', '150', '--input-script', '"wait 0.1;key Number4 down;wait 0.1;key Number4 up"')
        # R turns the layer of the road off again: the hill and its trees are back.
        'terrain-roads-off' = @('--scene', 'terrain', '--frames', '150',
            '--input-script', '"wait 0.1;key Number4 down;wait 0.1;key Number4 up;wait 1.2;key R down;wait 0.1;key R up"')
        'physics'     = @('--scene', 'physics', '--frames', '180')
        # C makes the bullet's collision detection continuous, P frees the box from its plane.
        'physics-bodies' = @('--scene', 'physics', '--frames', '180',
            '--input-script', '"wait 0.1;key C down;key P down;wait 0.1;key C up;key P up"')
        # N drops four crates onto the three at the start, one past the limit of six; X then despawns them and N drops one again.
        'physics-spawner' = @('--scene', 'physics', '--frames', '180', '--input-script',
            '"wait 0.1;key N down;wait 0.05;key N up;wait 0.05;key N down;wait 0.05;key N up;wait 0.05;key N down;wait 0.05;key N up;wait 0.05;key N down;wait 0.05;key N up;wait 0.3;key X down;wait 0.05;key X up;wait 0.05;key N down;wait 0.05;key N up"')
        # B blows up the three crates in the tray, V stops the fan and Z reverses the belt (checked in the log below).
        'physics-forces' = @('--scene', 'physics', '--frames', '180', '--input-script',
            '"wait 1;key B down;key V down;key Z down;wait 0.05;key B up;key V up;key Z up"')
        # U opens the walk over four surfaces, H shoots at the wood and the metal, O freezes the water and I drops more (checked in the log below).
        'physics-surfaces' = @('--scene', 'physics', '--frames', '300', '--input-script',
            '"wait 0.1;key U down;wait 0.05;key U up;wait 2;key H down;wait 0.05;key H up;wait 0.1;key H down;wait 0.05;key H up;wait 0.1;key O down;wait 0.05;key O up;wait 0.1;key I down;wait 0.05;key I up"')
        # Y opens the cable yard, G winds the winch in and J cuts the rope that lies over the bar (checked in the log below).
        'physics-cables' = @('--scene', 'physics', '--frames', '300', '--input-script',
            '"wait 0.1;key Y down;wait 0.05;key Y up;wait 2;key G down;wait 0.05;key G up;wait 1;key J down;wait 0.05;key J up"')
        # J cuts the rope and then a wire, Y takes the yard away with every tube that was drawn and Y builds it again (checked in the log below).
        'physics-cables-removed' = @('--scene', 'physics', '--frames', '240', '--input-script',
            '"wait 0.1;key Y down;wait 0.05;key Y up;wait 0.5;key J down;wait 0.05;key J up;wait 0.05;key J down;wait 0.05;key J up;wait 0.5;key Y down;wait 0.05;key Y up;wait 0.5;key Y down;wait 0.05;key Y up"')
        # K opens the compound yard, where the balls land in a tub and a bowl, and T switches the bottom of the tub off (checked in the log below).
        'physics-compounds' = @('--scene', 'physics', '--frames', '300', '--input-script',
            '"wait 0.1;key K down;wait 0.05;key K up"')
        'physics-compounds-open' = @('--scene', 'physics', '--frames', '300', '--input-script',
            '"wait 0.1;key K down;wait 0.05;key K up;wait 3;key T down;wait 0.05;key T up"')
        # R opens the breaking yard, where a ball goes through the pane and hits the wall; 8 blows up the wall, 9 shatters the crate and 0 repairs (checked in the log below).
        'physics-breakables' = @('--scene', 'physics', '--frames', '75', '--input-script',
            '"wait 0.1;key R down;wait 0.05;key R up"')
        'physics-breakables-blast' = @('--scene', 'physics', '--frames', '150', '--input-script',
            '"wait 0.1;key R down;wait 0.05;key R up;wait 1.2;key Number8 down;key Number9 down;wait 0.05;key Number8 up;key Number9 up"')
        'physics-breakables-repaired' = @('--scene', 'physics', '--frames', '150', '--input-script',
            '"wait 0.1;key R down;wait 0.05;key R up;wait 1.5;key Number0 down;wait 0.05;key Number0 up"')
        # Enter opens the training ground, where heavy balls knock two mannequins over and a light one makes the third flinch.
        # In the second run one of them got up again and 0 shows the bodies and joint limits (both checked in the log below).
        'physics-ragdolls' = @('--scene', 'physics', '--frames', '70', '--input-script', '"wait 0.1;key Enter down;wait 0.05;key Enter up"')
        'physics-ragdolls-up' = @('--scene', 'physics', '--frames', '420', '--input-script',
            '"wait 0.1;key Enter down;wait 0.05;key Enter up;wait 0.1;key Number0 down;wait 0.05;key Number0 up"')
        # Comma opens the rewind yard, 7 throws a ball at the tower and 8 runs time back; the picture is on the way back, the ball in the air again.
        'physics-rewind' = @('--scene', 'physics', '--frames', '150', '--input-script',
            '"wait 0.1;key Comma down;wait 0.05;key Comma up;wait 0.6;key Number7 down;wait 0.05;key Number7 up;wait 1.4;key Number8 down;wait 0.05;key Number8 up"')
        # Later the tower stands, the game goes on and 9 sends a ghost after the runner (checked in the log below).
        'physics-rewind-ghost' = @('--scene', 'physics', '--frames', '360', '--input-script',
            '"wait 0.1;key Comma down;wait 0.05;key Comma up;wait 0.6;key Number7 down;wait 0.05;key Number7 up;wait 1.4;key Number8 down;wait 0.05;key Number8 up;wait 2.9;key Number9 down;wait 0.05;key Number9 up"')
        # Period opens the bowling lane, 7 starts the scene over and records, the arrows and Space play, 8 ends the recording
        # and 9 replays it in a scene that starts over again; the picture is after its end (checked in the log below).
        'physics-session' = @('--scene', 'physics', '--frames', '340', '--input-script',
            '"wait 0.1;key Period down;wait 0.05;key Period up;wait 0.1;key Number7 down;wait 0.05;key Number7 up;wait 0.3;key Right down;wait 0.5;key Space down;wait 0.05;key Space up;wait 0.6;key Down down;wait 0.4;key Down up;key Right up;wait 0.3;key Number8 down;wait 0.05;key Number8 up;wait 0.2;key Number9 down;wait 0.05;key Number9 up"')
        'animation'   = @('--scene', 'animation', '--frames', '75')
        # T makes the mannequin run and G lets it wave with the upper body (checked in the log below).
        'animation-run' = @('--scene', 'animation', '--frames', '240', '--input-script',
            '"wait 1;key T down;wait 0.05;key T up;wait 1;key G down;wait 0.05;key G up"')
        # C looks closer at the mannequin on the blocks and K adds the constraint that points its arm (checked in the log below).
        'animation-constraints' = @('--scene', 'animation', '--frames', '200', '--input-script',
            '"wait 0.1;key C down;wait 0.05;key C up;wait 0.5;key K down;wait 0.05;key K up"')
        # C twice looks closer at the caped mannequin and B blows a wind that its spring bones feel (checked in the log below).
        'animation-springs' = @('--scene', 'animation', '--frames', '200', '--input-script',
            '"wait 0.1;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.75;key B down;wait 0.05;key B up"')
        # C three times turns to the crowd that takes fewer poses with distance, I draws the target's hitboxes and a click
        # shoots at its shin (checked in the log below).
        'animation-crowd' = @('--scene', 'animation', '--frames', '180', '--input-script',
            '"wait 0.1;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;key I down;wait 0.05;key I up;mouse 430 545;wait 1.4;button Left down;wait 0.05;button Left up"')
        # C four times looks at the faces and X goes on to the second expression, over a skinned face whose clips move its
        # neck and its weights (checked in the log below).
        'animation-face' = @('--scene', 'animation', '--frames', '150', '--input-script',
            '"wait 0.1;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.5;key X down;wait 0.05;key X up"')
        # C five times looks at the runner whose clips a state machine chooses: N walks, N runs and M jumps, which the picture
        # catches in the air (checked in the log below).
        'animation-controller' = @('--scene', 'animation', '--frames', '230', '--input-script',
            '"wait 0.1;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.2;key N down;wait 0.05;key N up;wait 1.1;key N down;wait 0.05;key N up;wait 1.3;key M down;wait 0.05;key M up"')
        # C six times looks at three people of different build that play the clips of one: U makes them run (checked in the log
        # below).
        'animation-humanoid' = @('--scene', 'animation', '--frames', '200', '--input-script',
            '"wait 0.1;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.05;key C down;wait 0.05;key C up;wait 0.7;key U down;wait 0.05;key U up"')
        'ui'          = @('--scene', 'ui', '--frames', '60')
        # The GUI widget gallery opened over the hall.
        'ui-gallery'  = @('--scene', 'ui', '--frames', '60',
            '--input-script', '"wait 0.1;key G down;wait 0.1;key G up"')
        # The Behaviour steps through three window sizes, then covers the display and goes back (checked in the log below).
        'ui-window'   = @('--scene', 'ui', '--frames', '90', '--input-script',
            '"wait 0.1;key Y down;wait 0.1;key Y up;wait 0.05;key Y down;wait 0.1;key Y up;wait 0.05;key Y down;wait 0.1;key Y up;wait 0.05;key F down;wait 0.2;key F up;wait 0.05;key F down;wait 0.1;key F up"')
        # The D-pad moves the cube right and A hops; N then listens for a new key, which H becomes and presses (checked in the log below).
        'ui-input'    = @('--scene', 'ui', '--frames', '150', '--input-script',
            '"wait 0.1;pad DPadRight down;wait 0.3;pad DPadRight up;pad A down;wait 0.1;pad A up;wait 0.7;key N down;wait 0.05;key N up;key H down;wait 0.05;key H up;wait 0.1;key H down;wait 0.05;key H up"')
        # Z shows the safe area of a phone. A finger dragged beside the widgets looks around, and its button logs where to (checked
        # in the log below).
        'ui-phone'    = @('--scene', 'ui', '--frames', '80', '--input-script',
            '"wait 0.1;key Z down;wait 0.1;key Z up;touch 1 down 640 420;wait 0.05;touch 1 move 740 370;wait 0.05;touch 1 up;wait 0.05;touch 2 down 1160 60;wait 0.05;touch 2 up;wait 0.05;touch 1 down 640 420;wait 0.05;touch 1 move 700 400;wait 0.05;touch 1 up"')
        # Two World canvases: clicks on a keypad open a door, whose sign and the corner's other canvases are then in view.
        'ui-terminal' = @('--scene', 'ui', '--frames', '150', '--input-script',
            '"wait 0.1;key Number5 down;wait 0.05;key Number5 up;wait 0.05;key Number5 down;wait 0.05;key Number5 up;wait 0.05;mouse 549 246;button left down;wait 0.05;button left up;wait 0.05;mouse 549 315;button left down;wait 0.05;button left up;wait 0.05;mouse 549 383;button left down;wait 0.05;button left up;wait 0.05;mouse 549 452;button left down;wait 0.05;button left up;wait 0.05;mouse 645 452;button left down;wait 0.05;button left up;wait 0.05;key Number5 down;wait 0.05;key Number5 up;wait 0.05;key Number5 down;wait 0.05;key Number5 up;wait 0.05;key Number5 down;wait 0.05;key Number5 up;wait 0.05"')
        # The stick moves a pointer over the curved monitor, X presses the switch and locks it, the D-pad sets the slider,
        # a name is typed, B releases it, and the Settings button opens the game's menu on the monitor.
        'ui-terminal-monitor' = @('--scene', 'ui', '--frames', '270', '--input-script',
            ('"wait 0.1;key Number5 down;wait 0.05;key Number5 up;wait 0.05;key Number5 down;wait 0.05;key Number5 up;wait 0.05;key Number5 down;wait 0.05;key Number5 up;wait 0.05;stick right -1 0;wait 0.52;stick right 0 0;wait 0.05;stick right 0 -1;wait 0.15;stick right 0 0;wait 0.05;pad X down;wait 0.05;pad X up;wait 0.05;' +
            'pad DPadDown down;wait 0.05;pad DPadDown up;wait 0.05;pad DPadRight down;wait 0.05;pad DPadRight up;wait 0.05;pad DPadRight down;wait 0.05;pad DPadRight up;wait 0.05;pad DPadDown down;wait 0.05;pad DPadDown up;wait 0.05;type Ada;wait 0.05;pad B down;wait 0.05;pad B up;wait 0.05;' +
            'stick right 1 0;wait 0.2;stick right 0 0;wait 0.05;stick right 0 1;wait 0.2;stick right 0 0;wait 0.05;pad X down;wait 0.05;pad X up;wait 0.05;pad DPadRight down;wait 0.05;pad DPadRight up;wait 0.05;pad A down;wait 0.05;pad A up;wait 0.05"'))
        # The ticket board: 6 looks at it and goes on to the next language, and 7 buys tickets. Greek first, then Arabic, which joins
        # its letters and runs from right to left (checked in the log below).
        'ui-language' = @('--scene', 'ui', '--frames', '100', '--input-script',
            '"wait 0.1;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number7 down;wait 0.05;key Number7 up;wait 0.05"')
        'ui-language-rtl' = @('--scene', 'ui', '--frames', '100', '--input-script',
            '"wait 0.1;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number6 down;wait 0.05;key Number6 up;wait 0.05;key Number7 down;wait 0.05;key Number7 up;wait 0.05;key Number7 down;wait 0.05;key Number7 up;wait 0.05"')
        # The settings menu: the pad turns the music down, the mouse and the keyboard cap the frame rate and put Hop on H, and
        # Escape closes it. H then hops and I opens the menu again (checked in the log below).
        'ui-settings' = @('--scene', 'ui', '--frames', '160', '--input-script',
            '"wait 0.1;key I down;wait 0.05;key I up;wait 0.05;pad DPadRight down;wait 0.05;pad DPadRight up;wait 0.05;pad A down;wait 0.05;pad A up;wait 0.05;pad DPadDown down;wait 0.05;pad DPadDown up;wait 0.05;pad DPadDown down;wait 0.05;pad DPadDown up;wait 0.05;pad DPadLeft down;wait 0.05;pad DPadLeft up;wait 0.05;pad DPadLeft down;wait 0.05;pad DPadLeft up;wait 0.05;mouse 290 132;button left down;wait 0.05;button left up;wait 0.05;mouse 785 336;button left down;wait 0.05;button left up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;mouse 428 132;button left down;wait 0.05;button left up;wait 0.05;mouse 677 416;button left down;wait 0.05;button left up;wait 0.05;key H down;wait 0.05;key H up;wait 0.05;key Escape down;wait 0.05;key Escape up;wait 0.05;key H down;wait 0.05;key H up;wait 0.05;key I down;wait 0.05;key I up;wait 0.05"')
        # The accessibility page after high contrast, a colour filter and larger text.
        'ui-settings-contrast' = @('--scene', 'ui', '--frames', '120', '--input-script',
            '"wait 0.1;key I down;wait 0.05;key I up;wait 0.05;mouse 515 132;button left down;wait 0.05;button left up;wait 0.05;mouse 592 216;button left down;wait 0.05;button left up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Up down;wait 0.05;key Up up;wait 0.05;key Up down;wait 0.05;key Up up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05"')
        # 0 walks up to the guard at the bridge and E starts his dialogue. Enter shows the rest of a line and goes on, which cuts
        # to the gate for the answers; the second one is under the pad's focus.
        'ui-dialogue' = @('--scene', 'ui', '--frames', '150', '--input-script',
            '"wait 0.1;key Number0 down;wait 0.05;key Number0 up;wait 0.1;key E down;wait 0.05;key E up;wait 0.1;key Enter down;wait 0.05;key Enter up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;pad A down;wait 0.05;pad A up;wait 0.05;pad A down;wait 0.05;pad A up;wait 0.05;pad A down;wait 0.05;pad A up;wait 0.6;pad DPadDown down;wait 0.05;pad DPadDown up;wait 0.05"')
        # The keyboard's 1 pays, and the dialogue calls the script that raises the bar (checked in the log below).
        'ui-dialogue-paid' = @('--scene', 'ui', '--frames', '180', '--input-script',
            '"wait 0.1;key Number0 down;wait 0.05;key Number0 up;wait 0.1;key E down;wait 0.05;key E up;wait 0.1;key Enter down;wait 0.05;key Enter up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;type 1;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.9"')
        # The cutscene: black bars, a camera on its way and the second line as a subtitle.
        'ui-cutscene' = @('--scene', 'ui', '--frames', '150', '--input-script', '"wait 0.1;key Number8 down;wait 0.05;key Number8 up"')
        'audio'       = @('--scene', 'audio', '--frames', '90')
        # O slides the pane over the radio and back, V talks over the music, P fades the snapshot in, C walks into the cave.
        # The meters in the log must follow (checked below). Deterministic runs mix without a device.
        'audio-changed' = @('--scene', 'audio', '--frames', '600', '--input-script',
            '"wait 1.5;key O down;wait 0.1;key O up;wait 1;key O down;wait 0.1;key O up;wait 0.4;key V down;wait 0.1;key V up;wait 2.4;key P down;wait 0.1;key P up;wait 1;key C down;wait 0.1;key C up"')
        '2d'          = @('--scene', '2d', '--frames', '90')
        # X flips the slimes, L turns the bricks' lighting off, P widens the panel and O sorts by depth.
        '2d-changed'  = @('--scene', '2d', '--frames', '90', '--input-script',
            '"wait 0.1;key X down;wait 0.05;key X up;key L down;wait 0.05;key L up;key P down;wait 0.05;key P up;key O down;wait 0.05;key O up"')
        # B adds 10,000 sprites that share the atlas (their draws are checked in the log below).
        '2d-crowd'    = @('--scene', '2d', '--frames', '90',
            '--input-script', '"wait 0.1;key B down;wait 0.05;key B up"')
        # W opens the side-scrolling level: a walking knight, the pixel-perfect camera that follows it and three parallax
        # layers, drawn at art resolution and enlarged. The second one draws at screen resolution, and H strikes, whose hit
        # event shakes the camera (both checked in the log below).
        '2d-level'    = @('--scene', '2d', '--frames', '120',
            '--input-script', '"wait 0.1;key W down;wait 0.05;key W up"')
        '2d-level-screen' = @('--scene', '2d', '--frames', '80', '--input-script',
            '"wait 0.1;key W down;wait 0.05;key W up;wait 0.1;key U down;wait 0.05;key U up;wait 0.2;key H down;wait 0.05;key H up"')
        # T shows the tilemap level: the character stands on the one-way planks it jumped through.
        '2d-tiles'    = @('--scene', '2d', '--frames', '215',
            '--input-script', '"wait 0.1;key T down;wait 0.05;key T up"')
        # G digs through the island, whose borders follow, and V hides the pipes and flowers of the front layer.
        '2d-tiles-changed' = @('--scene', '2d', '--frames', '90', '--input-script',
            '"wait 0.1;key T down;wait 0.05;key T up;wait 0.05;key G down;wait 0.05;key G up;key V down;wait 0.05;key V up"')
        # M adds a map of 512 by 512 tiles and zooms out to all of it (its draws are checked in the log below).
        '2d-tiles-large' = @('--scene', '2d', '--frames', '80', '--input-script',
            '"wait 0.1;key T down;wait 0.05;key T up;wait 0.05;key M down;wait 0.05;key M up;wait 0.05;key M down;wait 0.05;key M up"')
        # The debug views draw tiles and sprites too: the triangles of the tile level, and the layers of the side-scroller.
        '2d-tiles-wireframe' = @('--scene', '2d', '--frames', '90', '--debug-view', 'lit-wireframe',
            '--input-script', '"wait 0.1;key T down;wait 0.05;key T up"')
        '2d-level-overdraw' = @('--scene', '2d', '--frames', '90', '--debug-view', 'overdraw',
            '--input-script', '"wait 0.1;key W down;wait 0.05;key W up"')
        # L leaves no lit sprite in the view, and the overdraw view draws them all the same.
        '2d-unlit-overdraw' = @('--scene', '2d', '--frames', '60', '--debug-view', 'overdraw',
            '--input-script', '"wait 0.1;key L down;wait 0.05;key L up"')
        # E opens the yard of 2D physics, K throws a ball at the crates, and the hero walks over the hinge bridge and jumps
        # through a one-way platform to the coin. The second one cuts the bridge (both checked in the log below).
        '2d-physics'  = @('--scene', '2d', '--frames', '250', '--input-script',
            '"wait 0.1;key E down;wait 0.05;key E up;key K down;wait 0.05;key K up;key D down;wait 1.85;key D up;key Space down;wait 0.1;key Space up"')
        '2d-physics-changed' = @('--scene', '2d', '--frames', '160', '--input-script',
            '"wait 0.1;key E down;wait 0.05;key E up;wait 0.05;key F down;wait 0.05;key F up"')
        # N opens the tile level at night: torches, a swinging lantern, a spot light, a window and soft shadows. The second one
        # makes the shadows sharp (J), shades the statue itself (K) and puts the torches out (R); the third adds 64 lights and
        # 2,000 casters (Y, counted in the log below).
        '2d-night'    = @('--scene', '2d', '--frames', '90',
            '--input-script', '"wait 0.1;key N down;wait 0.05;key N up"')
        '2d-night-changed' = @('--scene', '2d', '--frames', '90', '--input-script',
            '"wait 0.1;key N down;wait 0.05;key N up;wait 0.05;key J down;wait 0.05;key J up;key K down;wait 0.05;key K up;key R down;wait 0.05;key R up"')
        '2d-night-crowd' = @('--scene', '2d', '--frames', '90', '--input-script',
            '"wait 0.1;key N down;wait 0.05;key N up;wait 0.05;key Y down;wait 0.05;key Y up"')
        # 1 opens the puppet with 2D bones: it waves, its other arm follows the firefly, and its shadow bends with it. The
        # second one changes the hat (2), the face (3) and the clip (4), whose arm goes in front of the head, and lets the
        # firefly go (5). The third brings 200 more in one draw (6, counted in the log below).
        '2d-puppet'   = @('--scene', '2d', '--frames', '90',
            '--input-script', '"wait 0.1;key Number1 down;wait 0.05;key Number1 up"')
        '2d-puppet-changed' = @('--scene', '2d', '--frames', '110', '--input-script',
            '"wait 0.1;key Number1 down;wait 0.05;key Number1 up;wait 0.2;key Number2 down;key Number3 down;key Number4 down;wait 0.05;key Number2 up;key Number3 up;key Number4 up;wait 0.05;key Number5 down;wait 0.05;key Number5 up"')
        '2d-puppet-crowd' = @('--scene', '2d', '--frames', '90', '--input-script',
            '"wait 0.1;key Number1 down;wait 0.05;key Number1 up;wait 0.05;key Number6 down;wait 0.05;key Number6 up"')
        'atmosphere'  = @('--scene', 'atmosphere', '--frames', '90')
        # G starts a breeze that the fog drifts with.
        'atmosphere-wind' = @('--scene', 'atmosphere', '--frames', '150',
            '--input-script', '"wait 0.1;key G down;wait 0.1;key G up"')
        'atmosphere-cumulus' = @('--scene', 'atmosphere', '--frames', '300',
            '--input-script', '"wait 0.1;key U down;wait 0.1;key U up"')
        'water'       = @('--scene', 'water', '--frames', '240')
        # H makes the ocean take the weather's wind.
        'water-wind' = @('--scene', 'water', '--frames', '120',
            '--input-script', '"wait 0.1;key H down;wait 0.1;key H up"')
        'water-twilight' = @('--scene', 'water', '--frames', '300',
            '--input-script', '"wait 0.1;key J down;wait 0.1;key J up"')
        # X watches the boat while the arrows drive it to the left and out to sea (checked in the log below).
        'water-boat' = @('--scene', 'water', '--frames', '300', '--input-script',
            '"wait 0.5;key X down;wait 0.05;key X up;key Up down;key Left down;wait 1.2;key Left up;wait 1.8;key X down;wait 0.05;key X up;wait 0.1;key X down;wait 0.05;key X up"')
        # The liquid tank: the dam break settles, then the Behaviour turns the tap off.
        'water-fluid' = @('--scene', 'water', '--frames', '150',
            '--input-script', '"wait 0.05;key T down;wait 0.05;key T up;wait 1;key Y down;wait 0.05;key Y up"')
        # K flies over the sunken colonnade, a second press rides the waterline and a third goes down to the sea bed, where
        # C halves the density of the water (checked in the log below).
        'water-caustics' = @('--scene', 'water', '--frames', '90', '--input-script', '"wait 0.1;key K down;wait 0.05;key K up"')
        'water-waterline' = @('--scene', 'water', '--frames', '150', '--input-script', '"wait 0.1;key K down;wait 0.05;key K up;wait 0.1;key K down;wait 0.05;key K up"')
        'water-underwater' = @('--scene', 'water', '--frames', '120', '--input-script',
            '"wait 0.1;key K down;wait 0.05;key K up;wait 0.1;key K down;wait 0.05;key K up;wait 0.1;key K down;wait 0.05;key K up;wait 0.1;key C down;wait 0.05;key C up"')
        'post'        = @('--scene', 'post', '--frames', '90')
        # Still camera, no depth of field: only the spinning objects carry motion blur.
        'post-static' = @('--scene', 'post', '--frames', '90', '--input-script',
            '"wait 0.1;key C down;wait 0.05;key C up;key D down;wait 0.05;key D up"')
        # Aimed near the sun past the slats, for god rays and the lens flare.
        'post-sun'    = @('--scene', 'post', '--look-at-sun', '--frames', '60')
        # P looks at the pressure washer; N has its Behaviour widen the fan of velocity-stretched streaks.
        'post-washer' = @('--scene', 'post', '--frames', '90',
            '--input-script', '"wait 0.1;key P down;wait 0.05;key P up;key N down;wait 0.05;key N up"')
        # G shows the pixel-art bay: an orthographic camera, a point light and neutral tone mapping, set by its Behaviour.
        'post-2d'     = @('--scene', 'post', '--frames', '90',
            '--input-script', '"wait 0.1;key G down;wait 0.05;key G up"')
        # H filters the sprite linearly and T returns to the ACES curve.
        'post-2d-linear' = @('--scene', 'post', '--frames', '90', '--input-script',
            '"wait 0.1;key G down;wait 0.05;key G up;key H down;wait 0.05;key H up;key T down;wait 0.05;key T up"')
        # X walks from the sunlit courtyard volume into the dark hall volume: the start, then the hall after adapting.
        'post-volumes' = @('--scene', 'post', '--frames', '60',
            '--input-script', '"wait 0.1;key X down;wait 0.05;key X up"')
        'post-volumes-hall' = @('--scene', 'post', '--frames', '300',
            '--input-script', '"wait 0.1;key X down;wait 0.05;key X up"')
        # U three times steps from High over Ultra and the script's own Minimal tier to Low: 75 % resolution, no lens effects.
        'post-low'    = @('--scene', 'post', '--frames', '90', '--input-script',
            '"wait 0.1;key U down;wait 0.05;key U up;wait 0.05;key U down;wait 0.05;key U up;wait 0.05;key U down;wait 0.05;key U up"')
        # B draws a wall of saturated glowing swatches once through each tone curve.
        'post-curves' = @('--scene', 'post', '--frames', '60',
            '--input-script', '"wait 0.1;key B down;wait 0.05;key B up"')
        # O opens the photo mode, D and W move its camera, the arrows and Enter pick the script's filter and P saves a picture of
        # twice the size; the second run then closes it and records a clip with Y (both checked in the log below).
        'post-photo'  = @('--scene', 'post', '--frames', '130', '--input-script',
            '"wait 0.1;key O down;wait 0.05;key O up;wait 0.1;key D down;key W down;wait 0.4;key D up;key W up;wait 0.05;key Right down;wait 0.05;key Right up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key P down;wait 0.05;key P up"')
        'post-photo-clip' = @('--scene', 'post', '--frames', '300', '--input-script',
            '"wait 0.1;key O down;wait 0.05;key O up;wait 0.1;key D down;key W down;wait 0.4;key D up;key W up;wait 0.05;key Right down;wait 0.05;key Right up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key Down down;wait 0.05;key Down up;wait 0.05;key Enter down;wait 0.05;key Enter up;wait 0.05;key P down;wait 0.05;key P up;wait 0.4;wait 0.05;key O down;wait 0.05;key O up;wait 0.05;key Y down;wait 0.05;key Y up;wait 1.5;wait 0.05;key Y down;wait 0.05;key Y up"')
        'actors'      = @('--scene', 'actors', '--frames', '180')
        # C puts the camera behind the course's character.
        'actors-play' = @('--scene', 'actors', '--frames', '90',
            '--input-script', '"wait 0.1;key C down;wait 0.1;key C up"')
        # T starts the camera director's station, B blends to its second camera and N shakes it (checked in the log below).
        'actors-cameras' = @('--scene', 'actors', '--frames', '200', '--input-script',
            '"wait 0.1;key T down;wait 0.1;key T up;wait 0.8;key B down;wait 0.1;key B up;wait 1.8;key N down;wait 0.1;key N up"')
        # H shows the guard's yard, where its behaviour tree sees the intruder and chases it. In the second run N makes a noise,
        # and by the end the guard has made an arrest and gone back to its round (both checked in the log below).
        'actors-guard' = @('--scene', 'actors', '--frames', '420', '--input-script',
            '"wait 0.1;key H down;wait 0.1;key H up"')
        'actors-guard-noise' = @('--scene', 'actors', '--frames', '500', '--input-script',
            '"wait 0.1;key H down;wait 0.1;key H up;wait 0.6;key N down;wait 0.1;key N up"')
        # K turns the arc sparks off, so the log reports a fixed segment count.
        'weather'     = @('--scene', 'weather', '--frames', '150',
            '--input-script', '"wait 0.1;key K down;wait 0.1;key K up"')
        # Snow settled (the preset blends over 3 s) under the thin cable: no dotted line of bare squares beneath it.
        'weather-snow' = @('--scene', 'weather', '--frames', '240',
            '--input-script', '"wait 0.1;key Number3 down;wait 0.1;key Number3 up"')
        # T flies to the snow field, where a car, a walker, a crate, a ball and a script leave marks (checked in the log below).
        'weather-tracks' = @('--scene', 'weather', '--frames', '240',
            '--input-script', '"wait 0.1;key T down;wait 0.1;key T up"')
        # T again looks at the shelter's mud floor, a mesh that takes marks.
        'weather-tracks-mud' = @('--scene', 'weather', '--frames', '150',
            '--input-script', '"wait 0.1;key T down;wait 0.1;key T up;wait 0.1;key T down;wait 0.1;key T up"')
        # 5 flies to the wind field, where a rolling fan's Wind zone bends the grass, a flag and seeds.
        'weather-wind' = @('--scene', 'weather', '--frames', '240',
            '--input-script', '"wait 0.1;key Number5 down;wait 0.1;key Number5 up"')
        # N has the Behaviour turn the stream into a whirlwind, and G draws the wind as arrows.
        'weather-wind-vortex' = @('--scene', 'weather', '--frames', '240', '--input-script',
            '"wait 0.1;key Number5 down;wait 0.1;key Number5 up;key N down;wait 0.1;key N up;key G down;wait 0.1;key G up"')
        # H has the Behaviour put paper boxes in a force zone that follows the wind, so the fan's stream pushes them.
        'weather-wind-boxes' = @('--scene', 'weather', '--frames', '180', '--input-script',
            '"wait 0.1;key Number5 down;wait 0.1;key Number5 up;key H down;wait 0.1;key H up"')
        # 6 opens the land with rain in the valley, snow on the peak and cloud shadows; once more goes
        # into the valley, and 7 has the Behaviour swap the weather of the two regions (all checked in the log below).
        'weather-regions' = @('--scene', 'weather', '--frames', '150',
            '--input-script', '"wait 0.1;key Number6 down;wait 0.1;key Number6 up"')
        'weather-regions-valley' = @('--scene', 'weather', '--frames', '150', '--input-script',
            '"wait 0.1;key Number6 down;wait 0.1;key Number6 up;wait 0.1;key Number6 down;wait 0.1;key Number6 up"')
        'weather-regions-swapped' = @('--scene', 'weather', '--frames', '420', '--input-script',
            '"wait 0.1;key Number6 down;wait 0.1;key Number6 up;key Number7 down;wait 0.1;key Number7 up"')
        # 8 starts a random schedule, whose first weather comes at once, and 9 takes the cloud shadows away.
        'weather-schedule' = @('--scene', 'weather', '--frames', '600', '--input-script',
            '"wait 0.1;key Number6 down;wait 0.1;key Number6 up;key Number8 down;key Number9 down;wait 0.1;key Number8 up;key Number9 up"')
        'vehicles'    = @('--scene', 'vehicles', '--frames', '120')
        # C puts the chase camera behind the player car.
        'vehicles-chase' = @('--scene', 'vehicles', '--frames', '90',
            '--input-script', '"wait 0.1;key C down;wait 0.1;key C up"')
        'scripting'   = @('--scene', 'scripting', '--frames', '300')
        # The Main flag moved to the overhead camera: the window shows the whole island from above. F1 prints the passes of a
        # frame (checked in the log below).
        'scripting-overhead' = @('--scene', 'scripting', '--frames', '300',
            '--input-script', '"wait 0.1;key C down;wait 0.1;key C up;wait 2;key F1 down;wait 0.1;key F1 up"')
        'scripting-terraced' = @('--scene', 'scripting', '--frames', '300',
            '--input-script', '"wait 0.5;key M down;wait 0.1;key M up"')
        # Y slows the launch sequence to a quarter and then pauses it with the ball in the air (checked in the log below).
        'scripting-slow' = @('--scene', 'scripting', '--frames', '300', '--input-script',
            '"wait 3.3;key Y down;wait 0.05;key Y up;wait 1;key Y down;wait 0.05;key Y up"')
        # J hits the crates twice, 9 saves while they fall, two more hits follow and 0 loads (checked in the log below).
        'scripting-saves' = @('--scene', 'scripting', '--frames', '300', '--input-script',
            '"wait 1;key J down;wait 0.05;key J up;wait 0.05;key J down;wait 0.05;key J up;wait 0.3;key Number9 down;wait 0.05;key Number9 up;key J down;wait 0.05;key J up;wait 0.05;key J down;wait 0.05;key J up;wait 1;key Number0 down;wait 0.05;key Number0 up"')
    }
    # Tests that cannot share a process with others, each with the reason.
    $isolated = [ordered]@{}

    $names = if ($Scene) { $Scene | Select-Object -Unique } else { $scenes.Keys }
    foreach ($name in $names) { if (-not $scenes.Contains($name)) { throw "Unknown scene '$name'. Known: $($scenes.Keys -join ', ')" } }

    New-Item -ItemType Directory -Force $OutDir, $references | Out-Null
    $failed = @()

    # These write a save slot or settings, so each gets a folder of its own. In its own process a test then builds its
    # pipelines from nothing, since their cache lives there too.
    $saving = 'scripting-saves', 'post-photo', 'post-photo-clip', 'ui-input', 'ui-settings', 'ui-settings-contrast', 'ui-terminal-monitor', 'ui-dialogue', 'ui-dialogue-paid'
    function Get-SavesFolder([string]$name) {
        if ($name -notin $saving) { return }
        $saves = Join-Path $OutDir "saves\$name"
        Remove-Item $saves -Recurse -Force -ErrorAction Ignore
        $saves
    }
    function Get-SandboxArguments([string]$name) { @($scenes[$name]) + @('--deterministic', '--screenshot', (Join-Path $OutDir "$name.png")) + $ExtraArgs }

    # Runs one test in its own process. Returns what went wrong, or nothing.
    function Invoke-Alone([string]$name) {
        $shot = Join-Path $OutDir "$name.png"
        $log = Join-Path $OutDir "$name.log"
        Remove-Item $shot -ErrorAction Ignore
        $saves = Get-SavesFolder $name
        # The Sandbox occasionally fails to start right after the previous one exited, so retry.
        for ($try = 1; ; $try++) {
            $localData = $env:VULTURED_LOCAL_APP_DATA
            if ($saves) { $env:VULTURED_LOCAL_APP_DATA = $saves }
            try { $p = Start-Process $exe -ArgumentList (Get-SandboxArguments $name) -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err" }
            finally { $env:VULTURED_LOCAL_APP_DATA = $localData }
            if (-not $p.WaitForExit(120000)) { $p.Kill(); return 'the Sandbox did not exit within 120 s' }
            if (Test-Path $shot) { break }
            if ($try -ge 3) { Get-Content $log, "$log.err" | Out-Host; return "the Sandbox made no picture (exit $($p.ExitCode))" }
            Start-Sleep -Seconds 2
        }
        if ($p.ExitCode -ne 0) { "Sandbox exit $($p.ExitCode)" }
    }

    # Plays tests one after another in one Sandbox (samples/Sandbox/SceneBatch.cs). Returns its result for each by name. A
    # Sandbox that dies loses the test it was in, and another one plays the rest. How it exits counts for its last test.
    function Invoke-Batch([string[]]$names) {
        $results = @{}
        $list = Join-Path $OutDir 'batch.json'
        foreach ($name in $names) { Remove-Item (Join-Path $OutDir "$name.png"), (Join-Path $OutDir "$name.log") -ErrorAction Ignore }
        while ($pending = @($names | Where-Object { -not $results.ContainsKey($_) })) {
            $entries = foreach ($name in $pending) {
                # The quotes keep a script one argument on a command line.
                @{ name = $name; args = @(Get-SandboxArguments $name | ForEach-Object { $_.Trim('"') }); log = Join-Path $OutDir "$name.log"; localData = Get-SavesFolder $name }
            }
            ConvertTo-Json @($entries) -Depth 4 | Set-Content $list
            Remove-Item "$list.results" -ErrorAction Ignore
            # ExtraArgs and paths may hold spaces, and only the list file goes on the command line.
            $p = Start-Process $exe -ArgumentList '--batch', "`"$list`"" -PassThru -RedirectStandardOutput "$list.log" -RedirectStandardError "$list.err"
            $written = 0
            $since = [Diagnostics.Stopwatch]::StartNew()
            while (-not $p.WaitForExit(500)) {
                $now = if (Test-Path "$list.results") { (Get-Item "$list.results").Length } else { 0 }
                if ($now -ne $written) { $written = $now; $since.Restart() }
                elseif ($since.Elapsed.TotalSeconds -gt 120) { $p.Kill(); $p.WaitForExit(); break }
            }
            if (Test-Path "$list.results") { foreach ($line in Get-Content "$list.results") { $result = ConvertFrom-Json $line; $results[$result.name] = $result } }
            $lost = $pending | Where-Object { -not $results.ContainsKey($_) } | Select-Object -First 1
            if (-not $lost) {
                # 3 also says that the last test crashed, which its result tells already.
                $last = $results[$pending[-1]]
                if ($p.ExitCode -ne 0 -and $last.status -eq 'ok') {
                    Get-Content "$list.err" | Select-Object -Last 5 | Out-Host
                    ($last.status, $last.error) = 'lost', "the Sandbox did not close properly after it, the last test (exit $($p.ExitCode))"
                }
                break
            }
            Write-Host "The Sandbox ended before the batch did (exit $($p.ExitCode)):"
            Get-Content "$list.err" | Select-Object -Last 5 | Out-Host
            # 3 says that it stopped by itself after a test that crashed. Without a result it never got to its first one.
            if ($p.ExitCode -ne 3 -or $lost -eq $pending[0]) {
                $at = $pending.IndexOf($lost)
                $results[$lost] = [pscustomobject]@{ name = $lost; status = 'lost'; error = "the Sandbox ended in it or did not go on for 120 s (exit $($p.ExitCode))"; before = if ($at) { $pending[$at - 1] } }
            }
        }
        $results
    }

    # Compares the pictures of tests with their references, all in one process. Returns the comparer's line for each by name.
    function Compare-Pictures([string[]]$names) {
        $lines = @{}
        $names = @($names | Where-Object { (Test-Path (Join-Path $references "$_.png")) -and (Test-Path (Join-Path $OutDir "$_.png")) })
        if (-not $names) { return $lines }
        $list = Join-Path $OutDir 'compare.txt'
        $names | ForEach-Object { "$references\$_.png|$OutDir\$_.png|$OutDir\$_.diff.png" } | Set-Content $list
        $index = 0
        & dotnet $compare --list $list --threshold $Threshold --max-fraction $MaxFraction --min-psnr $MinPsnr | ForEach-Object { $lines[$names[$index++]] = $_ }
        $lines
    }

    # Whether a test that ran did what it is there to show: its log first, then its picture.
    function Test-Run([string]$name, [string]$problem, [string]$comparison) {
        $output = Get-Content (Join-Path $OutDir "$name.log") -Raw -ErrorAction Ignore
        $validation = if ($output -match 'validation errors: (\d+)') { [int]$Matches[1] } else { -1 }
        if ($problem -or $validation -ne 0) {
            Write-Host "FAIL $name : $problem, validation errors: $validation"
            return $false
        }

        if ($name -eq 'atmosphere-cumulus' -and $output -notmatch 'Atmosphere demo: cumulus clouds on') {
            Write-Host "FAIL $name : the Behaviour did not enable the cumulus profile"
            return $false
        }

        if ($name -eq 'animation-run' -and ($output -notmatch 'Animation demo: Behaviour set the pace to run after 2 steps' -or
                $output -notmatch 'Animation demo: upper body waves')) {
            Write-Host "FAIL $name : expected two footstep events before the run and a wave on the upper body"
            return $false
        }
        if ($name -eq 'animation-constraints' -and $output -notmatch 'Animation demo: arm 0 and gaze [0-5] degrees off the lantern, 2 feet on the ground') {
            Write-Host "FAIL $name : expected the arm and the gaze to follow the lantern and both feet to find the ground"
            return $false
        }
        if ($name -eq 'animation-springs' -and $output -notmatch 'Animation demo: wind 10 m/s, the cape hangs ([3-9]|1\d)\d degrees off the vertical') {
            Write-Host "FAIL $name : expected the Behaviour's wind in the springs and the cape off the vertical"
            return $false
        }
        if ($name -eq 'animation-crowd' -and ($output -notmatch 'Animation demo: \d\d of 84 recruits at a lower rate' -or
                $output -notmatch 'Animation demo: the shot hit LowerLeg\.[LR] on the Target, group Weak spot')) {
            Write-Host "FAIL $name : expected most of the crowd at a lower rate and the shot on the target's shin"
            return $false
        }
        if ($name -eq 'animation-face' -and $output -notmatch 'Animation demo: the face looks Surprised, browUp 1\.00, oh 0\.90, smile 0\.00 of 12 targets') {
            Write-Host "FAIL $name : expected the Behaviour to leave the smile for the surprised face"
            return $false
        }
        if ($name -eq 'animation-controller' -and ($output -notmatch 'Animation demo: runner Idle to Walk, speed > 0\.3' -or
                $output -notmatch 'Animation demo: runner Walk to Run, speed > 2 ' -or
                $output -notmatch 'Animation demo: runner Run to Air/Rise, jump is on, grounded is on')) {
            Write-Host "FAIL $name : expected the parameters of the Behaviour to take the runner from idle through walk and run into the air"
            return $false
        }
        if ($name -eq 'animation-humanoid' -and ($output -notmatch 'Animation demo: stroller#Stroll moves Stout 0\.[67] m/s, Mannequin 1\.[23] m/s, Lanky 1\.[67] m/s' -or
                $output -notmatch 'Animation demo: stroller#Run moves Stout 1\.[789] m/s, Mannequin 3\.[123] m/s, Lanky 4\.[0123] m/s')) {
            Write-Host "FAIL $name : expected the clips of the mannequin to move each figure by the length of its legs"
            return $false
        }
        if ($name -eq 'water-boat' -and $output -notmatch 'Boat demo: back on the quay, [3-9]\.\d m/s, heading (2[7-9]|3[0-4])\d') {
            Write-Host "FAIL $name : expected the arrow keys to drive the floating boat to the left"
            return $false
        }
        if ($name -eq 'water-underwater' -and ($output -notmatch 'Dive demo: the camera went into Sea' -or
                $output -notmatch 'Dive demo: the water is clear, density 0\.5')) {
            Write-Host "FAIL $name : expected the event of the camera going under and the Behaviour to clear the water"
            return $false
        }
        if ($name -eq 'water-fluid' -and $output -notmatch 'Fluid demo: tap off') {
            Write-Host "FAIL $name : the Behaviour did not turn the tap off"
            return $false
        }

        if (($name -eq 'reflections-probes-flat' -and $output -notmatch 'Reflection probe demo: Behaviour set box projection to False') -or
                ($name -eq 'reflections-probes-off' -and $output -notmatch 'Reflection probe demo: Behaviour hid the probes')) {
            Write-Host "FAIL $name : expected the script to change the probes"
            return $false
        }
        if ($name -eq 'physics' -and $output -notmatch 'Body settings demo: the bullet passed the wall \(Discrete\)') {
            Write-Host "FAIL $name : expected the bullet to pass the thin wall without continuous collision"
            return $false
        }
        if ($name -eq 'physics-spawner' -and ($output -notmatch 'dropped a crate, 6 live and 0 pooled, 22 bodies' -or
                $output -notmatch 'despawned the crates, 0 live and 6 pooled, 16 bodies' -or
                $output -notmatch 'dropped a crate, 1 live and 5 pooled, 17 bodies')) {
            Write-Host "FAIL $name : expected the spawner to stop at six crates, free their bodies and reuse the pooled ones"
            return $false
        }
        if ($name -eq 'actors-cameras' -and ($output -notmatch 'Camera director demo: blending to Crane' -or
                $output -notmatch 'Camera director demo: live on Crane' -or $output -notmatch 'Camera director demo: trauma 0\.\d\d from the blast')) {
            Write-Host "FAIL $name : expected a finished blend to the Crane camera and a shake from the blast"
            return $false
        }
        if ($name -eq 'physics-forces' -and ($output -notmatch 'Force zone demo: the belt now runs left, parcel at' -or
                $output -notmatch 'Force zone demo: the belt now runs right, parcel at -1\.1 m' -or
                $output -notmatch 'Force zone demo: fan off' -or $output -notmatch 'Force zone demo: the explosion pushed 3 crates')) {
            Write-Host "FAIL $name : expected the reversed belt to carry the parcel to its left end and the explosion to push three crates"
            return $false
        }
        if ($name -eq 'physics-surfaces' -and ($output -notmatch 'the walker steps on wood, wood-step-\d' -or $output -notmatch 'the walker steps on metal, metal-step-\d' -or
                $output -notmatch 'Metal hit Wood at \d\.\d m/s, wood-crash-\d' -or $output -notmatch 'Metal hit Grass at \d\.\d m/s, metal-hit-\d' -or
                $output -notmatch 'Behaviour shot Wood\.' -or $output -notmatch 'the walker steps on ice, ice-step-\d')) {
            Write-Host "FAIL $name : expected steps that follow the floor, the sound of each pair, a shot at the wood and steps on the frozen water"
            return $false
        }
        if ($name -eq 'physics-cables' -and ($output -notmatch 'Cable demo: Behaviour hung 12 cables' -or
                $output -notmatch 'Cable demo: the winch goes to 1\.0 m, the rope pulls \d\d\d N' -or $output -notmatch 'Cable demo: cut the rope into 2\.\d m and 2\.\d m')) {
            Write-Host "FAIL $name : expected twelve cables, a winch with its load on the rope and a rope cut in two"
            return $false
        }
        if ($name -eq 'physics-cables-removed' -and ($output -notmatch 'Cable demo: cut a wire, now Simulated\.' -or
                $output -notmatch 'Cable demo: Behaviour removed the yard\.' -or ([regex]::Matches($output, 'Behaviour hung 12 cables')).Count -ne 2)) {
            Write-Host "FAIL $name : expected a cut wire, and the yard removed and built again"
            return $false
        }
        if ($name -like 'physics-compounds*' -and ($output -notmatch 'Compound demo: Behaviour built a chair of 6 shapes and 46\.2 kg, its mesh in \d hulls and 48\.\d kg, a tub of 13 shapes and a bowl of \d+ hulls' -or
                $output -notmatch 'a ball landed on the Seat of the Chair\.' -or $output -notmatch 'a ball landed on the Bottom of the Tub\.' -or $output -notmatch 'a ball landed on the Bowl of the Bowl\.' -or
                ($name -eq 'physics-compounds-open') -ne ($output -match 'Behaviour switched the bottom of the tub off\.'))) {
            Write-Host "FAIL $name : expected the compounds with their masses, balls that name the shape they land on, and the bottom off when T is pressed"
            return $false
        }
        if ($name -like 'physics-ragdolls*' -and ($output -notmatch 'Behaviour made 12 bodies of 75 kg from the model\.' -or
                $output -notmatch "Heavy ball hit 'Falls' on the \S+ and knocked it over\." -or $output -notmatch "Light ball hit 'Flinches' on the \S+\." -or
                $output -match "'Falls' is GettingUp\." -or ($name -eq 'physics-ragdolls-up') -ne ($output -match "(?s)'Gets up' is Ragdoll\..*'Gets up' is GettingUp\..*'Gets up' is Animated\."))) {
            Write-Host "FAIL $name : expected the balls to knock two mannequins over, one of them to get up in the longer run, and the third to flinch"
            return $false
        }
        if ($name -like 'physics-breakables*' -and ($output -notmatch 'Behaviour cut a pane into 70 pieces, a wall into 90 in 24 chunks and a crate into 24\.' -or
                $output -notmatch 'pieces came off the Pane in \d+ parts, hit by the Ball\.' -or $output -notmatch 'pieces came off the Wall in \d+ parts, hit by the Ball\.' -or
                ($name -eq 'physics-breakables-blast') -ne ($output -match 'Behaviour shattered the crate into 24 pieces\.') -or
                ($name -eq 'physics-breakables-repaired') -ne ($output -match 'Behaviour repaired everything, 0 parts are left\.'))) {
            Write-Host "FAIL $name : expected the ball to break the pane and the wall, and the explosion, the crate and the repair when their keys are pressed"
            return $false
        }
        if ($name -like 'physics-rewind*' -and ($output -notmatch 'Rewind demo: [0-6] of 10 crates stand after 1 balls, Behaviour turns time back\.' -or
                ($name -eq 'physics-rewind-ghost') -ne ($output -match 'Rewind demo: time went back 2\.\d s, 10 of 10 crates stand and 0 balls were thrown\.' -and
                    $output -match 'Rewind demo: a ghost repeats \d\.\d s of the runner'))) {
            Write-Host "FAIL $name : expected the ball to knock crates down, time to put all of them back up, and a ghost when 9 is pressed"
            return $false
        }
        if ($name -eq 'physics-session' -and ($output -notmatch 'Session demo: Behaviour recorded 1\d\d frames in \d+ bytes\.' -or
                $output -notmatch 'Session demo: the replay did exactly the same over 1\d\d frames\.')) {
            Write-Host "FAIL $name : expected the recorded round to replay to the same checksums"
            return $false
        }
        if ($name -eq 'physics-bodies' -and ($output -notmatch 'Body settings demo: the bullet stopped at the wall \(Continuous\)' -or
                $output -match 'passed the wall \(Continuous\)' -or $output -notmatch 'Behaviour set the locked axes to None')) {
            Write-Host "FAIL $name : expected continuous collision to stop every bullet and the Behaviour to free the box"
            return $false
        }

        if ($name -eq 'water-twilight' -and $output -notmatch 'Water demo: physical twilight on') {
            Write-Host "FAIL $name : the Behaviour did not enable the physical sky"
            return $false
        }

        if ($name -eq 'materials' -and $output -notmatch 'Asset format demo: mesh swap completed') {
            Write-Host "FAIL $name : the Behaviour did not swap the mesh"
            return $false
        }
        if ($name -eq 'materials-mapping' -and ($output -notmatch 'Texture mapping demo: wall 3 x 3, turned 30 degrees\.' -or
                $output -notmatch 'Texture mapping demo: projection TriplanarWorld\.')) {
            Write-Host "FAIL $name : expected the Behaviour to change the wall's transform and the rocks' projection"
            return $false
        }
        if ($name -eq 'materials-instances' -and $output -notmatch 'Material instance demo: parent roughness 0\.80, instance 0\.80, override 0\.90\.') {
            Write-Host "FAIL $name : expected the instance to follow its parent's roughness and the override to keep its own"
            return $false
        }
        if ($name -eq 'materials-shaders' -and $output -notmatch 'Shader asset demo: lines off, instance 14 waves of 0\.02, node along 1\.') {
            Write-Host "FAIL $name : expected the instance and the node to keep their own shader values and follow the rest"
            return $false
        }
        if ($name -eq 'materials-glass-weighted' -and $output -notmatch 'Glass demo: Behaviour set Transparency to WeightedBlended\.') {
            Write-Host "FAIL $name : expected the Behaviour to switch the transparency mode"
            return $false
        }
        if ($name -eq 'materials-import' -and ($output -notmatch 'Model import demo: \d+ triangles, .*variants Midnight, Brass\.' -or
                $output -notmatch 'Model import demo: variant MIDNIGHT\.')) {
            Write-Host "FAIL $name : expected the Behaviour to read the model's report and show its first variant"
            return $false
        }
        if ($name -eq 'surfaces' -and ($output -notmatch 'Decal demo: Behaviour spawned an impact' -or
                $output -notmatch 'Last frame: .*VisibleDecals = 5\b')) {
            Write-Host "FAIL $name : expected four authored decals and one impact from the Behaviour"
            return $false
        }

        if (($name -eq 'surfaces-lods' -and $output -notmatch 'Level of detail demo: levels 0 1 2 2 3 4 4, \d+ triangles, bias 1\.') -or
                ($name -eq 'surfaces-lods-bias' -and $output -notmatch 'Level of detail demo: levels 2 3 4 4 4 4 4, \d+ triangles, bias 0\.25\.')) {
            Write-Host "FAIL $name : expected simpler levels for the models further away"
            return $false
        }

        if (($name -eq 'surfaces-textures' -and $output -notmatch 'Texture hall demo: levels 0 0 1 1 2 2 2 2 3 3 3 3, 15\.0 of 20 MiB, 12 streamed') -or
                ($name -eq 'surfaces-textures-budget' -and ($output -notmatch 'Texture hall demo: jumped to the far end, sharp' -or
                $output -notmatch 'Texture hall demo: levels [\d ]+ 0, \d\.\d of 6 MiB'))) {
            Write-Host "FAIL $name : expected the nearest textures sharp within the budget, and the requested one whole"
            return $false
        }

        if ($name -eq 'surfaces-layers' -and ($output -notmatch 'Dynamic layers demo: colour blue' -or
                $output -notmatch 'Dynamic layers demo: sweep done, dirt \d+')) {
            Write-Host "FAIL $name : expected the Behaviour to paint blue and finish its wash sweep"
            return $false
        }

        if ($name -eq 'lighting' -and ($output -notmatch 'Projector demo: Behaviour set FoV 30 and intensity 520' -or
                $output -notmatch 'Last frame: .*VisibleProjectors = 2, ProjectorShadowMaps = 2\b')) {
            Write-Host "FAIL $name : expected the Behaviour optics change and two rendered projector shadow maps"
            return $false
        }
        if ($name -eq 'lighting-plane' -and $output -notmatch 'Area light demo: soft box plane hidden, intensity 14\.') {
            Write-Host "FAIL $name : expected the Behaviour to hide the soft box plane and keep its intensity"
            return $false
        }
        if ($name -eq 'lighting-hard-shadows' -and $output -notmatch 'Soft shadow demo: shadows hard\.') {
            Write-Host "FAIL $name : expected the Behaviour to switch both lights to hard shadows"
            return $false
        }
        if ($name -eq 'lighting-profiles-changed' -and ($output -notmatch 'Light profile demo: the first character takes light on channels 200\.' -or
                $output -notmatch 'Light profile demo: the first lamp has the profile builtin:WallWasher\.')) {
            Write-Host "FAIL $name : expected the Behaviour to swap the light channels and shift the light profiles"
            return $false
        }
        if ($name -eq 'lighting-beams-changed' -and ($output -notmatch 'Light beam demo: beam quality High\.' -or
                $output -notmatch 'Light beam demo: cookie beam\.' -or $output -notmatch 'Light beam demo: the fog scatters 3 of the window light\.' -or
                $output -notmatch 'Light beam demo: 8 shadowed lights\.')) {
            Write-Host "FAIL $name : expected the Behaviour to change the beams' quality, shape and strength and to add six lights"
            return $false
        }
        if ($name -eq 'lighting-normals' -and $output -notmatch 'Debug view demo: Normals\.') {
            Write-Host "FAIL $name : expected the Behaviour to step to the normals"
            return $false
        }
        if ($name -eq 'atmosphere' -and $output -notmatch 'Fog clearing demo: Behaviour added a Clear box clearing 0\.95 of the fog\.') {
            Write-Host "FAIL $name : expected the Behaviour to add the clearing volume"
            return $false
        }
        if ($name -eq 'post-washer' -and $output -notmatch 'Pressure washer demo: Behaviour set the fan half-angle to 0\.38 rad\.') {
            Write-Host "FAIL $name : expected the Behaviour to widen the washer's fan"
            return $false
        }
        if ($name -like 'post-2d*' -and $output -notmatch 'Pixel art demo: Orthographic view, Neutral tone mapping, Point filter\.') {
            Write-Host "FAIL $name : expected the Behaviour to open the orthographic view with point-filtered textures"
            return $false
        }
        if ($name -eq 'post-2d-linear' -and ($output -notmatch 'Behaviour set the sprite filter to Linear\.' -or
                $output -notmatch 'Behaviour set tone mapping to Aces\.')) {
            Write-Host "FAIL $name : expected the Behaviour to change the sprite's filter and the tone mapping"
            return $false
        }
        if ($name -eq 'post-low' -and $output -notmatch 'Quality demo: Low at 75 % \(chosen\)\.') {
            Write-Host "FAIL $name : expected the Behaviour to step to the Low tier"
            return $false
        }
        if ($name -eq 'post-curves' -and $output -notmatch 'Tone curve demo: Behaviour shows Aces, Neutral, AgX, AgXPunchy, AgXGolden side by side\.') {
            Write-Host "FAIL $name : expected the Behaviour to show the tone curves"
            return $false
        }
        if ($name -like 'post-photo*' -and $output -notmatch 'Photo demo: saved yard\.png of 2560x1440, filter Arcade, camera moved 1\.[67] m\.') {
            Write-Host "FAIL $name : expected the photo mode to save a picture of twice the window's size with the filter and the moved camera"
            return $false
        }
        if ($name -eq 'post-photo-clip' -and ($output -notmatch 'Photo demo: photo mode closed, game speed 1' -or
                $output -notmatch 'Photo demo: clip of 960x540, 1\.6 s, 49 frames, 0 dropped, by [^,]+, on disk True\.')) {
            Write-Host "FAIL $name : expected the game to go on after the photo mode and the Behaviour to record a clip"
            return $false
        }
        if ($name -eq 'post-volumes-hall' -and $output -notmatch 'Post volume demo: in the hall\. Hall weight 1\.00 .*saturation 0\.75 .*fog 0\.010 .*exposure \+') {
            Write-Host "FAIL $name : expected the hall's overrides at full weight and a brighter automatic exposure"
            return $false
        }
        if ($name -eq 'weather' -and $output -notmatch 'Electric arc demo: 144 rendered segments\.') {
            Write-Host "FAIL $name : expected three arcs with branches after the Behaviour disabled sparks"
            return $false
        }
        if ($name -eq 'weather-tracks' -and $output -notmatch 'Ground marks demo: \d+ tiles, wheels 1[0-9] cm deep') {
            Write-Host "FAIL $name : the car left no tracks in the snow"
            return $false
        }
        if (($name -eq 'weather-wind-boxes' -and $output -notmatch 'Wind demo: boxes follow the wind on') -or
            ($name -eq 'water-wind' -and $output -notmatch 'Water demo: sea follows the wind on, \d+\.\d m/s') -or
            ($name -eq 'atmosphere-wind' -and $output -notmatch 'Atmosphere demo: fog follows the wind on')) {
            Write-Host "FAIL $name : the Behaviour did not make it follow the wind"
            return $false
        }
        if (($name -eq 'actors-guard' -and $output -notmatch 'Guard demo: the beacon goes from Calm to Alarm/Bright') -or
            ($name -eq 'actors-guard-noise' -and $output -notmatch '(?s)Guard demo: a noise\..*Calm to Alarm/Bright.*Guard demo: 1 arrests\..*to Calm\.')) {
            Write-Host "FAIL $name : expected the guard to raise the alarm, and after the noise to make an arrest and give the all-clear"
            return $false
        }
        if ($name -eq 'weather-wind-vortex' -and $output -notmatch 'Fan: Vortex on, wind at the flag was \d+\.\d m/s') {
            Write-Host "FAIL $name : the Behaviour did not turn the fan's stream into a whirlwind"
            return $false
        }
        if (($name -eq 'weather-regions-valley' -and $output -notmatch 'Weather demo: the camera is in Valley weather') -or
            ($name -eq 'weather-regions-swapped' -and $output -notmatch 'Weather demo: Peak snow in the valley, Valley rain on the peak') -or
            ($name -eq 'weather-schedule' -and $output -notmatch '(?s)Weather demo: forecast Rain in 0 s, Clear in \d+ s.*cloud shadows off.*Broken clouds to Rain over 5 s.*Rain to Clear over 6 s')) {
            Write-Host "FAIL $name : the Behaviour did not change the weather as its log should say"
            return $false
        }
        if ($name -eq 'scripting-overhead' -and ($output -notmatch 'Frame breakdown: Frame 1280x720: \d+ passes, \d{3,} draw calls' -or
                $output -notmatch '(?s)Shadow 0: .*Opaque: [\d.]+ ms, \d{2,} draw calls.*Tone map: .*Canvas 2D: ' -or
                $output -notmatch 'Frame breakdown: .+ has the most triangles, in \d+ draws\.')) {
            Write-Host "FAIL $name : F1 did not print the passes of the frame in order"
            return $false
        }
        if ($name -eq 'scripting-slow' -and
            $output -notmatch '(?s)time scale 0\.25, 1 landings, 2 low and 2 high entries\..*time scale 0, 1 landings, 2 low and 2 high entries\.') {
            Write-Host "FAIL $name : expected one launch through both gates and back before the key, and none in slow motion"
            return $false
        }
        if ($name -eq 'audio-changed' -and ($output -notmatch 'playing Audio/theme\.ogg\. Master -\d+ dB, Music -(1|2)\d dB, SFX -2\d dB, Voice -60 dB' -or
                $output -notmatch 'the pane covers the radio\. .*SFX -3\d dB.*radio gain 0\.0\d' -or
                $output -notmatch 'the voice ducks the music\. .*Music -(2[4-9]|3\d) dB.*Voice -1\d dB' -or
                $output -notmatch "the snapshot 'Paused' is in effect\. .*SFX -[3-6]\d dB" -or
                $output -notmatch 'the listener is in the cave\. .*echo 0\.60')) {
            Write-Host "FAIL $name : expected the meters to show the music, the covered radio, the ducking, the snapshot and the cave's echo"
            return $false
        }
        if ($name -eq '2d-changed' -and ($output -notmatch 'Sprite demo: Behaviour sorts by Depth' -or
                $output -notmatch "Behaviour set the bricks' Lit to False" -or $output -notmatch 'Behaviour set the panel to 6\.4 units')) {
            Write-Host "FAIL $name : expected the Behaviour to change the sort mode, the bricks and the panel"
            return $false
        }
        if ($name -eq '2d-level' -and $output -notmatch 'Sprite level: the walk raised its fourth step\.') {
            Write-Host "FAIL $name : expected the knight's walk to raise its step events"
            return $false
        }
        if ($name -eq '2d-level-screen' -and ($output -notmatch 'draws at screen resolution, 4 screen pixels to one of the art\.' -or
                $output -notmatch 'Sprite level: the stroke hit and shook the camera\.')) {
            Write-Host "FAIL $name : expected the Behaviour to switch the resolution and the stroke to hit"
            return $false
        }
        if ($name -eq '2d-crowd' -and $output -notmatch 'Last frame: .*Sprites = 10017, TileChunks = 0, SpriteDraws = [1-5]\b') {
            Write-Host "FAIL $name : expected 10,000 more sprites in the draws the scene already had"
            return $false
        }
        if ($name -eq '2d-physics' -and ($output -notmatch 'the hero stepped on the bridge\.' -or $output -notmatch 'the hero steps on grass\.' -or $output -notmatch 'the hero steps on wood\.' -or $output -notmatch 'the hero took the coin\.' -or
                $output -notmatch 'the hero landed on a one-way platform\.' -or ([regex]::Matches($output, 'stepped on the bridge')).Count -ne 1)) {
            Write-Host "FAIL $name : expected the hero to step on the bridge once, take the coin and land on the platform"
            return $false
        }
        if ($name -eq '2d-physics-changed' -and $output -notmatch 'Behaviour cut the bridge\.') {
            Write-Host "FAIL $name : the Behaviour did not cut the bridge"
            return $false
        }
        if ($name -eq '2d-tiles-changed' -and ($output -notmatch 'dug Earth, which sounds like earth, at 24, 12\.' -or
                $output -notmatch "front layer's Visible to False")) {
            Write-Host "FAIL $name : expected the Behaviour's ray to hit the island's colliders, and the front layer to hide"
            return $false
        }
        if ($name -eq '2d-tiles-large' -and $output -notmatch 'Last frame: .*TileChunks = 256, SpriteDraws = 512\b') {
            Write-Host "FAIL $name : expected 262,144 tiles in one draw per chunk and one more for its animated tile"
            return $false
        }
        if ($name -eq '2d-night-changed' -and ($output -notmatch "set the lights' ShadowSoftness to 0\." -or
                $output -notmatch "set the statue's SelfShadow to True\." -or $output -notmatch 'put the torches out\.')) {
            Write-Host "FAIL $name : expected the Behaviour to change the shadows and the torches"
            return $false
        }
        if ($name -eq '2d-night-crowd' -and $output -notmatch 'Last frame: .*Lights2D = 64, ShadowEdges2D = 1\d{4}\b') {
            Write-Host "FAIL $name : expected 64 lights with the edges of 2,000 casters"
            return $false
        }
        if ($name -eq '2d-puppet' -and $output -notmatch "Puppet: the clip raised 'Blinked'\.") {
            Write-Host "FAIL $name : expected the clip of the rig to raise its event"
            return $false
        }
        if ($name -eq '2d-puppet-changed' -and ($output -notmatch 'gave it the crown\.' -or $output -notmatch 'made it look happy\.' -or
                $output -notmatch 'plays Cheer\.' -or $output -notmatch 'weight of the reaching arm to 0\.')) {
            Write-Host "FAIL $name : expected the Behaviour to change the hat, the face, the clip and the reaching arm"
            return $false
        }
        if ($name -eq '2d-puppet-crowd' -and $output -notmatch 'Last frame: .*Sprites = 20\d, TileChunks = 0, SpriteDraws = [1-3]\b') {
            Write-Host "FAIL $name : expected 200 more rigs in the draws the scene already had"
            return $false
        }
        if ($name -eq 'ui-input' -and
            $output -notmatch '(?s)hop 1 with Gamepad, cube at x 0\.5\d\..*rebind Bound, Hop is on Key/H, 0 conflicts\..*hop 2 with KeyboardMouse') {
            Write-Host "FAIL $name : expected the pad to move the cube and hop, and H to hop once it was bound"
            return $false
        }
        if ($name -eq 'ui-phone' -and $output -notmatch 'looked 0\.40 right and 0\.20 up with Touch') {
            Write-Host "FAIL $name : expected a dragged finger to look around and the on-screen button to center the view"
            return $false
        }
        if ($name -eq 'ui-settings' -and
            $output -notmatch '(?s)closed with Settings menu: music 90 %, Amber lamp, 30 fps cap, contrast False, Hop on Key/H\..*hop 1 with KeyboardMouse') {
            Write-Host "FAIL $name : expected the menu to change a volume, the frame-rate cap and a binding, and H to hop"
            return $false
        }
        if ($name -eq 'ui-language-rtl' -and $output -notmatch "(?s)Languages: Deutsch, '1 Karte'.*Languages: Polski, '1 bilet'.*right to left True") {
            Write-Host "FAIL $name : expected the board to go through its languages, with their plural forms"
            return $false
        }
        if ($name -eq 'ui-dialogue-paid' -and
            $output -notmatch "(?s)Halt!.*with 3 coins.*answered 'Pay two coins\.'.*Two it is.*talk over, 1 coins left, paid true, gate open") {
            Write-Host "FAIL $name : expected the answer to take two coins and to open the gate"
            return $false
        }
        if ($name -eq 'ui-terminal' -and $output -notmatch 'Keypad: code 2580 is right\.') {
            Write-Host "FAIL $name : expected the clicks on the keypad in the scene to enter the code"
            return $false
        }
        if ($name -eq 'ui-terminal-monitor' -and
            $output -notmatch "(?s)monitor locked, light True, brightness 0\.5.*monitor released, light False, brightness 0\.6, operator 'Ada'\..*monitor locked") {
            Write-Host "FAIL $name : expected the gamepad to switch the light off, move the slider and leave the monitor, and the name to be typed"
            return $false
        }
        if ($name -eq 'ui-window' -and
            $output -notmatch '(?s)Windowed 1600 \S+ 900.*Windowed 960 \S+ 540.*Windowed 1280 \S+ 720.*Borderless \d+ \S+ \d+.*Windowed 1280 \S+ 720') {
            Write-Host "FAIL $name : expected the Behaviour to resize the window three times and to enter and leave fullscreen"
            return $false
        }
        if ($name -eq 'terrain-tunnel' -and ($output -notmatch 'Tunnel: 16 layers, 28 cells cut' -or
                $output -notmatch 'the ball rolled through the hole and is \d+\.\d m under the hill')) {
            Write-Host "FAIL $name : expected the ball to roll through the hole and under the hill"
            return $false
        }
        if ($name -eq 'terrain-sculpt' -and ($output -notmatch 'the crater is 6\.0 m deep and the mound \d+\.\d m above it' -or
                $output -notmatch 'the ball rolled into the crater, \d+\.\d m down\.')) {
            Write-Host "FAIL $name : expected a crater, a mound and a ball that rolls into the crater"
            return $false
        }
        if ($name -eq 'terrain-sculpt-stamp' -and $output -notmatch 'pressed rings into the ground, [23]\.\d m high') {
            Write-Host "FAIL $name : expected the rings pressed into the ground"
            return $false
        }
        if ($name -like 'terrain-roads*' -and ($output -notmatch 'the pass moved \d+ m, (\d+) of 263169 samples' -or [int]$Matches[1] -gt 40000)) {
            Write-Host "FAIL $name : expected a moved point of the road to compose only the ground around it"
            return $false
        }
        if ($name -eq 'terrain-roads-off' -and $output -notmatch "'Hill road' is off") {
            Write-Host "FAIL $name : expected the layer of the road to be off"
            return $false
        }
        if ($name -eq 'terrain-tunnel-changed' -and ($output -notmatch 'the hole is filled\.' -or
                $output -notmatch 'painted Ochre clay above the mouth\.' -or $output -match 'rolled through the hole')) {
            Write-Host "FAIL $name : expected the filled hole to stop the ball, and other ground above the mouth"
            return $false
        }
        if ($name -eq 'scripting-saves' -and ($output -notmatch 'Save station saves 2 hits and 2 chips, crate 2 at (.+?)\.\s*(\r?\n)' -or
                $output -notmatch ('Save station restored 2 hits and 2 chips, crate 2 at ' + [regex]::Escape($Matches[1]) + '\.'))) {
            Write-Host "FAIL $name : expected the load to bring back the two hits, their two chips and the crates in the air"
            return $false
        }

        $reference = Join-Path $references "$name.png"
        if ($Update) {
            Copy-Item (Join-Path $OutDir "$name.png") $reference -Force
            Write-Host "UPDATED $name -> $reference"
            return $true
        }
        if (-not (Test-Path $reference)) {
            Write-Host "FAIL $name : no reference at $reference (run with -Update)"
            return $false
        }
        Write-Host "$comparison  [$name; validation errors: $validation]"
        $comparison.StartsWith('PASS')
    }

    function Test-Alone([string]$name) {
        $problem = Invoke-Alone $name
        Test-Run $name $problem $(if (-not $Update) { (Compare-Pictures $name)[$name] })
    }

    $clock = [Diagnostics.Stopwatch]::StartNew()
    $leaks = @()
    $shared = if ($Separate -or $Update) { @() } else { @($names | Where-Object { -not $isolated.Contains($_) }) }
    $again = @()
    if ($shared) {
        $results = Invoke-Batch $shared
        $lines = Compare-Pictures $shared
        foreach ($name in $shared) {
            $result = $results[$name]
            $problem = if ($result.status -ne 'ok') { "$($result.status) $($result.step): $($result.error)" }
            if (-not (Test-Run $name $problem $lines[$name])) { $again += $name }
        }
        $sums = $results.Values | Where-Object status -eq 'ok' | Measure-Object loadSeconds, frameSeconds, unloadSeconds -Sum
        $perTest = Join-Path $OutDir 'batch-results.jsonl'
        $shared | ForEach-Object { ConvertTo-Json $results[$_] -Compress } | Set-Content $perTest
        # There are no sums when no test played to its end.
        if ($sums) {
            Write-Host ("{0} of {1} tests played to their end in the shared process: {2:F0} s loading scenes, {3:F0} s of frames, {4:F0} s unloading. Per test in {5}" -f
                $sums[0].Count, $shared.Count, $sums[0].Sum, $sums[1].Sum, $sums[2].Sum, $perTest)
        }
    }
    foreach ($name in $names) {
        if ($name -in $again) {
            Write-Host "Running $name alone, since it failed after $($results[$name].before ?? 'nothing') in the shared process."
            # What the shared process drew and logged stays beside the rerun, to find what leaked.
            foreach ($end in 'png', 'diff.png', 'log') {
                $file = Join-Path $OutDir "$name.$end"
                if (Test-Path $file) { Move-Item $file (Join-Path $OutDir "$name.batch.$end") -Force }
            }
            if (Test-Alone $name) { $leaks += "$name (after $($results[$name].before ?? 'nothing'))" }
            else { $failed += $name }
        }
        elseif ($name -notin $shared -and -not (Test-Alone $name)) { $failed += $name }
    }
    Remove-Item (Join-Path $OutDir 'saves') -Recurse -Force -ErrorAction Ignore

    Write-Host "Images in $OutDir"
    Write-Host ('{0} tests in {1:F0} s.' -f @($names).Count, $clock.Elapsed.TotalSeconds)
    if ($leaks) {
        Write-Host 'STATE LEAK: these tests pass alone and fail in a process that ran other scenes before, as a game that switches scenes would:'
        $leaks | ForEach-Object { Write-Host "  $_" }
    }
    if ($failed) { Write-Host "Fail alone too: $($failed -join ', ')" }
    if ($failed -or $leaks) { Write-Host 'Render test FAILED.'; exit 1 }
    Write-Host $(if ($Update) { 'References updated.' } else { 'Render test passed.' })
}
finally { $guiLock.ReleaseMutex() }
