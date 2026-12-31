#!/bin/zsh
set -eu
exec "$(dirname "$0")/Try Remote.command" --authoring
