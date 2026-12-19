import {inject, Injectable} from '@angular/core';
import {AuthService} from '@auth0/auth0-angular';
import {firstValueFrom} from 'rxjs';
import * as signalR from '@microsoft/signalr';
import {Configuration} from '../shared/configuration.service';
import {LogService} from '../shared/log.service';
import {environment} from '../../environments/environment';

@Injectable({providedIn: 'root'})
export class LogbookHubConnectionService {
  private _auth = inject(AuthService);
  private _log = inject(LogService);
  private _hub?: signalR.HubConnection;
  // Shared in-flight start promise so concurrent callers perform only one negotiate/start.
  private _connectPromise?: Promise<void>;

  public async getConnectedHub(): Promise<signalR.HubConnection> {
    if (!this._hub)
      this._hub = this.buildConnection();

    if (this._hub.state === signalR.HubConnectionState.Connected)
      return this._hub;

    if (!this._connectPromise) {
      this._connectPromise = this._hub.start()
        .finally(() => {
          this._connectPromise = undefined;
        });
    }

    await this._connectPromise;

    return this._hub;
  }

  private buildConnection(): signalR.HubConnection {
    const builder = new signalR.HubConnectionBuilder()
      .withUrl(Configuration.logbookHubUrl(), {
        accessTokenFactory: async () => {
          const isAuthenticated = await firstValueFrom(this._auth.isAuthenticated$);
          if (!isAuthenticated)
            return '';

          try {
            return (await firstValueFrom(this._auth.getAccessTokenSilently())) ?? '';
          } catch (err) {
            this._log.warn('SignalR token acquisition failed; connecting without token', err);
            return '';
          }
        }
      })
      .withAutomaticReconnect();

    if (!environment.production)
      builder.configureLogging(signalR.LogLevel.Information);

    const hub = builder.build();

    hub.onreconnecting(err => this._log.warn('SignalR reconnecting', err));
    hub.onreconnected(id => this._log.debug('SignalR reconnected', id));
    hub.onclose(err => this._log.error(err));

    return hub;
  }
}
