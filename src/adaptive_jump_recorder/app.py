from __future__ import annotations

import sys

from PySide6.QtWidgets import QApplication, QMessageBox

from .main_window import MainWindow
from .windows_capture import IS_WINDOWS


def main() -> int:
    app = QApplication(sys.argv)
    app.setApplicationName("Adaptive Jump Recorder")
    app.setOrganizationName("AdaptiveJump")

    if not IS_WINDOWS:
        QMessageBox.information(
            None,
            "Windows required",
            "Adaptive Jump Recorder currently captures mouse Raw Input on Windows 10/11.\n\n"
            "You can inspect the source on other platforms, but recording is disabled.",
        )

    window = MainWindow()
    window.show()
    return app.exec()


if __name__ == "__main__":
    raise SystemExit(main())
