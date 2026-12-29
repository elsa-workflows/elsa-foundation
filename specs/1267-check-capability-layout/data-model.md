# Evidence model

A project owns a root path and root namespace. A source has a current owner, relative path, declared namespace and zero or more symbols. A reference connects two symbols and their capabilities. A finding identifies rule, owner, subject and observed violation. Pair old and current subjects via the move map. Preserve only equivalent findings. Removed subjects do not produce new findings.

These are observations for verification. No application data is persisted.
