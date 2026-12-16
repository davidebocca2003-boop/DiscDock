# Classics integration

The Linux dashboard groups related controls in one scrolling workspace with a shared output bar. **PS4 Batch** processes existing PS4 dumps and GP4 projects, **Classics** creates a package from PS1, PS2 or PSP discs, **PKG Inspector** inspects existing packages, and **Diagnostics** explains failures. Classics keeps disc order, title and output visible. The setup and emulator options can be expanded as needed.

The reference implementation is [SvenGDK's archived Linux builder](https://github.com/SvenGDK/PS-Classics-fPKG-Builder/tree/4ced2fad3e79f4aab76779663eedf904a7dc2bec/Linux). Launching the upstream app would require a separate window and its publishing tools. The native integration uses the existing package engines and keeps the emulator templates and optional data in a user-selected folder. The source and installer do not include those assets.

1. Read disc metadata and preserve the ordered input paths. Validate the console-specific inputs before allocating a large output file.
2. Resolve emulator files, apply the selected settings, and assemble a private GP4. Reference original disc files directly. PSP EBOOT conversion, when selected, operates on a private copy.
3. Use the existing queue to build, validate and verify the resulting package. Keep errors in Diagnostics and offer cancellation and inspection from Classics.
4. Exercise disc parsing and all three build paths with small synthetic files. Treat console interoperability as a separate check with actual emulator assets.
