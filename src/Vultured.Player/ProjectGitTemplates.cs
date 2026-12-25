namespace Vultured.Player;

internal static class ProjectGitTemplates
{
    public static void Write(string directory)
    {
        WriteTemplate(".gitignore", """
            [Bb]in/
            [Oo]bj/
            .cache/
            /.build-cache/
            /Library/
            /Build/
            /Builds/
            /artifacts/
            /.editor-layout.ini
            /.editor-preferences.json
            /.editor-preferences.json.bak
            /.editor-views/
            /.editor.lock
            """);
        WriteTemplate(".gitattributes", """
            # Keep authored scene JSON as text.
            *.scene.json text
            *.meta text
            *.obj text

            *.glb binary
            *.fbx binary
            *.bin binary
            *.png binary
            *.jpg binary
            *.jpeg binary
            *.tga binary
            *.bmp binary
            *.webp binary
            *.dds binary
            *.ktx2 binary
            *.hdr binary
            *.exr binary
            *.raw binary
            *.wav binary
            *.ogg binary
            *.mp3 binary
            *.flac binary
            *.opus binary
            *.m4a binary
            *.mp4 binary
            *.avi binary
            *.ttf binary
            *.otf binary

            # For large binaries, teams that use Git LFS can opt in with
            # git lfs track "*.glb"
            """);

        void WriteTemplate(string name, string contents)
        {
            var path = Path.Combine(directory, name);
            if (!File.Exists(path)) Workspace.Write(path, contents + "\n", overwrite: false);
        }
    }
}
