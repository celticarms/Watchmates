# Publishing Watchmates

GitHub Actions packages the managed binaries in this directory's inputs folder. Only maintainers building a new release need the private references described in BUILD.md. Never commit game assemblies, saves, profiles or live connection details.

1. Update the three project versions, mod/mod.toml, documentation and release/notes.md. Use a numeric version such as 0.22.0.
2. For a local packaging test, use Linux x86-64 with GCC, curl and tar to run `bash server/linux/run.sh native` from the repository root. Copy the resulting libbox2d.so and libimgui.so to .tools/native/ on your Windows build machine. These can be reused until the native sources change. Actions rebuilds them for each tag.
3. On Windows x64 with PowerShell 7, .NET 10 SDK and local refs, run `./release/package.ps1 -Build -Tag 0.22.0` with the new version. Inspect the three archives in .tools/releases/<version>. The script refreshes the Watchmates binaries and the licensed Harmony dependency from the build.
4. Review and commit the source, documentation and updated release/inputs files. Push main, then run `git tag 0.22.0` and `git push origin 0.22.0` with the new version, without a v prefix.
5. Check Publish Watchmates under Actions. It checks versions, builds native libraries, tests the extracted packages and publishes a GitHub Release with SHA-256 hashes. Rerun a failed job for transient errors. Never move a published tag.
