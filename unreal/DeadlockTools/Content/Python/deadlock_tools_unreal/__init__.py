# SPDX-License-Identifier: MIT
"""The Deadlock Tools plugin for Unreal Engine: receives packages from the app and imports them.

branding, package, names and listener are pure Python (no unreal module), so the listener's thread never touches the
engine and their tests run in any Python. jobs and importer run on the game thread.
"""
