"""Where the game's Unity Editor lives on this machine, and how to launch it without a window."""

import os
from pathlib import Path
import subprocess
import sys

_VERSION = '6000.3.2f1'

if sys.platform == 'win32':
    _DEFAULT = f'C:/Program Files/Unity/Hub/Editor/{_VERSION}/Editor/Unity.exe'
elif sys.platform == 'darwin':
    _DEFAULT = f'/Applications/Unity/Hub/Editor/{_VERSION}/Unity.app/Contents/MacOS/Unity'
else:
    _DEFAULT = str(Path.home() / f'Unity/Hub/Editor/{_VERSION}/Editor/Unity')

# UNITY_EDITOR overrides the Unity Hub install location.
UNITY = Path(os.environ.get('UNITY_EDITOR', _DEFAULT))

# Popen flag that hides the Editor's console window; POSIX only accepts 0.
NO_WINDOW = getattr(subprocess, 'CREATE_NO_WINDOW', 0)
