import {inject, Injectable, NgZone} from '@angular/core';
import {Subject} from 'rxjs';
import * as signalR from '@microsoft/signalr';
import {LogbookHubConnectionService} from './logbook-hub-connection.service';

export interface LogChangedEvent {
  operation: 'created' | 'updated' | 'deleted' | 'imported';
  logId?: number;
  activationId?: number;
  call?: string;
  source: string;
  occurredUtc: string;
  version: number;
}

@Injectable({providedIn: 'root'})
export class LogUpdatesService {
  private _zone = inject(NgZone);
  private _hubConnectionSvc = inject(LogbookHubConnectionService);
  private _hub?: signalR.HubConnection;
  // Prevents duplicate event handlers when ensureConnected is called multiple times.
  private _handlersRegistered = false;
  private _seenVersions = new Set<number>();

  readonly changed$ = new Subject<LogChangedEvent>();

  async ensureConnected(): Promise<void> {
    this._hub = await this._hubConnectionSvc.getConnectedHub();
    if (this._handlersRegistered)
      return;

    this._hub.on('log.changed', (evt: LogChangedEvent) => {
      if (!evt?.version)
        return;

      if (this._seenVersions.has(evt.version))
        return;

      this._seenVersions.add(evt.version);

      if (this._seenVersions.size > 1000) {
        const recent = [...this._seenVersions].sort((a, b) => b - a).slice(0, 500);
        this._seenVersions = new Set<number>(recent);
      }

      this._zone.run(() => this.changed$.next(evt));
    });

    this._handlersRegistered = true;
  }
}
