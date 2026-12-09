#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Application Status Manager
Manages the app state and tray icon status based on initialization checks
"""

from utils.core.logging import get_logger

log = get_logger()


class AppStatus:
    """
    Manages application status based on skin download state.
    
    Checks:
    - Skins downloaded from repository
    - Skin previews downloaded
    
    Status:
    - locked.png: Skins not downloaded OR previews not downloaded
    - golden unlocked.png: Skins and previews downloaded
    """
    
    def __init__(self, tray_manager=None):
        """
        Initialize the AppStatus manager
        
        Args:
            tray_manager: TrayManager instance to update status icon
        """
        self.tray_manager = tray_manager
        self._skins_downloaded = False
        self._previews_downloaded = False
        self._download_process_complete = False  # Track if download process is complete
        self._last_status = None  # Track last status to avoid duplicate logging
        self._last_update_time = 0  # Throttle updates
        
    def check_previews_downloaded(self) -> bool:
        """
        Spec 007: the library is remote, so "previews downloaded" is no longer a state.

        A preview is fetched next to the package the first time a skin is used; asking
        whether the whole library has pictures would just walk a folder that is meant to
        stay small. Keeping the method (and returning True) lets callers stay unchanged.
        """
        return True

    def check_skins_downloaded(self) -> bool:
        """
        Spec 007: skins are fetched on demand, so this is always "ready".

        It used to mean "the mirror finished"; there is no mirror any more. The first pick of
        a skin downloads that one package in about a second, which is not a startup concern.
        """
        return True

    def update_status(self, force=False):
        """
        Update the application status by checking skin download state
        
        Args:
            force: Force update even if throttled (optional)
        """
        import time
        
        # Throttle updates to prevent spam (max once per second)
        current_time = time.time()
        if not force and (current_time - self._last_update_time) < 1.0:
            return
        
        self._last_update_time = current_time
        
        # Check each component
        self._skins_downloaded = self.check_skins_downloaded()
        self._previews_downloaded = self.check_previews_downloaded()
        
        
        # Determine status level - only show unlocked if download process is complete
        all_ready = (self._skins_downloaded and self._previews_downloaded and self._download_process_complete)
        
        # Determine current status
        if all_ready:
            current_status = "unlocked"
        else:
            current_status = "locked"
        
        # Only log and update if status changed
        if current_status != self._last_status or force:
            self._last_status = current_status
            
            # Update tray icon
            if self.tray_manager:
                self.tray_manager.set_status(current_status)
            
            # Log status change
            separator = "=" * 80
            if all_ready:
                log.info(separator)
                log.info("APP STATUS: READY")
                log.info(separator)
            else:
                log.info(separator)
                log.info("APP STATUS: STARTING")
                log.info(f"   Skins: {'Downloaded' if self._skins_downloaded else 'Pending'}")
                log.info(f"   Previews: {'Downloaded' if self._previews_downloaded else 'Pending'}")
                log.info(separator)
    
    def mark_skins_downloaded(self):
        """Mark skins as downloaded and update status"""
        self._skins_downloaded = True
        self.update_status(force=True)
    
    def mark_previews_downloaded(self):
        """Mark previews as downloaded and update status"""
        self._previews_downloaded = True
        self.update_status(force=True)
    
    def mark_download_process_complete(self):
        """Mark download process as complete and update status"""
        self._download_process_complete = True
        self.update_status(force=True)
    
    
    def get_status_summary(self) -> dict:
        """
        Get a summary of the current status
        
        Returns:
            Dictionary with status of each component
        """
        return {
            'skins_downloaded': self._skins_downloaded,
            'previews_downloaded': self._previews_downloaded,
            'all_ready': (self._skins_downloaded and self._previews_downloaded)
        }
    
    @property
    def is_ready(self) -> bool:
        """Check if all components are ready"""
        return (self._skins_downloaded and self._previews_downloaded)
