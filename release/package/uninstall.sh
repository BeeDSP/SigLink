#!/bin/bash
# SigLink: remove the SigmaStudio plugin (same as install.sh --uninstall).
exec bash "$(dirname "$0")/install.sh" --uninstall "$@"
