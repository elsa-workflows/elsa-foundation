# Design choices

The current `type_folder` inspects every ancestor. `find_problems` builds `old_modules` and skips an entire module with a surviving technical folder. Together these reject a legitimate local group and hide new unrelated violations. Compare precise findings instead. Marking a whole project migrated would recreate the blind spot.

The existing comparison reads using directives and detects slices from endpoint names. Neither proves which symbol a consumer uses. Rely on compiler evidence for private access, aliases and qualified names. Keep deterministic path checks cheap. Avoid a new mandatory project or a manual registry of every folder.
