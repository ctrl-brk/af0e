import {Component, DestroyRef, inject, model, OnInit, signal, ViewEncapsulation} from '@angular/core';
import {ActivatedRoute} from '@angular/router';
import {TableLazyLoadEvent, TableModule} from 'primeng/table';
import {LogbookService} from '../../services/logbook.service';
import {Utils} from '../../shared/utils';
import {adifDetailsToAdifFile} from '../../models/adif-details.model';
import {QsoSummaryModel} from '../../models/qso-summary.model';
import {NotificationService} from '../../shared/notification.service';
import {LogService} from '../../shared/log.service';
import {Tag} from 'primeng/tag';
import {FormsModule, ReactiveFormsModule} from '@angular/forms';
import {FloatLabel} from 'primeng/floatlabel';
import {SortDirection} from '../../shared/sort-direction.enum';
import {DatePicker} from 'primeng/datepicker';
import {Dialog} from 'primeng/dialog';
import {QsoComponent} from '../qso/qso.component';
import {TooltipModule} from 'primeng/tooltip';
import {ButtonDirective} from 'primeng/button';
import {ModeSeverityPipe, QsoModePipe} from '../../shared/pipes';
import {DatePipe} from '@angular/common';
import {AppAuthService} from '../../services/auth.service';
import {QsoEditComponent, QsoEditParams} from '../qso/qso-edit.component';
import {QsoEditMode} from '../../shared/qso-edit-mode.enum';
import {LogUpdatesService} from '../../services/log-updates.service';
import {ContextMenu} from 'primeng/contextmenu';
import {Download} from '@primeicons/angular/download';
import {FileImport} from '@primeicons/angular/file-import';
import {Plus} from '@primeicons/angular/plus';
import {Search} from '@primeicons/angular/search';
import {MenuItem} from 'primeng/api';
import {AdifImportResponseModel} from '../../models/adif-import-response.model';
import {NotificationMessageModel, NotificationMessageSeverity} from '../../shared/notification-message.model';
import {Upload} from '@primeicons/angular/upload';

@Component({
  selector: 'app-log-content',
  templateUrl: './log-content.component.html',
  styleUrl: './log-content.component.scss',
  encapsulation: ViewEncapsulation.None,
  imports: [
    ButtonDirective,
    DatePicker,
    DatePipe,
    Dialog,
    FloatLabel,
    FormsModule,
    QsoComponent,
    TableModule,
    Tag,
    TooltipModule,
    ModeSeverityPipe,
    QsoModePipe,
    QsoEditComponent,
    ContextMenu,
    Download,
    FileImport,
    Plus,
    Search,
    Upload,
    ReactiveFormsModule,
  ],
})
export class LogContentComponent implements OnInit {
  private _activatedRoute = inject(ActivatedRoute)
  private _destroyRef = inject(DestroyRef);
  protected _authSvc = inject(AppAuthService);
  private _lbSvc = inject(LogbookService);
  private _logUpdatesSvc = inject(LogUpdatesService);
  private _ntfSvc = inject(NotificationService);
  private _log = inject(LogService);

  private _call: string | null = null;
  // Dedupes repeated PrimeNG init lazy events that carry the same query state.
  private _lastLoadSignature: string | null = null;
  private gridState = {skip: 0, take: 50, sortDirection: SortDirection.Descending, sortBy: 'date'};

  protected cmItems = signal<MenuItem[]>([]);
  protected selectedQso!: QsoSummaryModel;
  protected logEntries = signal<QsoSummaryModel[]>([]);
  protected totalRecords = signal(0);
  protected qsoEditParams = signal<QsoEditParams>({});
  protected readonly QsoEditMode = QsoEditMode; // for template access
  protected qsoEditMode = QsoEditMode.Add;
  protected lotwDate = signal<Date>(new Date());
  protected lotwDlgVisible = signal(false);
  protected lotwLoading = signal(false);
  protected adifImportLoading = signal(false);

  //selectedId = signal(0);
  loading = signal(false);
  exportingAdif = signal(false);
  qsoDateRange = model<Date[]>([]); // model() for two-way binding
  qsoMinDate = signal<Date | undefined | null>(undefined);
  qsoMaxDate = signal<Date | undefined | null>(undefined);
  dateRangeTitle = signal('');
  qsoDetailsVisible = model(false); // model() for two-way binding with dialog
  qsoEditVisible = model(false); // model() for two-way binding with dialog
  myCallsign = signal('');


  ngOnInit() {
    const adminSub = this._authSvc.hasRoleAsync('Admin').subscribe(isAdmin => {
      this.cmItems.set(isAdmin ? [{
        label: 'Delete', icon: 'pi pi-trash', command: () => { this.onDeleteQso(this.selectedQso); }
      }] : []);
    });
    const now = new Date();
    this.qsoMinDate.set(new Date(2009, 4));
    this.qsoMaxDate.set(new Date(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate()));
    this.qsoDateRange.set([this.qsoMinDate()!, this.qsoMaxDate()!]);
    this.onDateRangeFocus(false);

    const sub = this._activatedRoute.paramMap.subscribe({
      next: (x) => {
        let prefix = x.get('prefix') ? x.get('prefix') + '/' : '';
        let call = x.get('call');
        let suffix = x.get('suffix') ? '/' + x.get('suffix') : '';
        this._call = call ? `${prefix}${call}${suffix}` : null;
        this.onCallChange(this._call);
      }
    });

    this._logUpdatesSvc.ensureConnected().catch(err => this._log.error(err));
    const updatesSub = this._logUpdatesSvc.changed$.subscribe(evt => {
      if (evt.operation !== 'created' && evt.operation !== 'updated' && evt.operation !== 'imported')
        return;

      if (this._call && evt.call && this._call.toUpperCase() !== evt.call.toUpperCase())
        return;

      this.reloadLog();
    });

    this._destroyRef.onDestroy(() => {
      sub.unsubscribe();
      updatesSub.unsubscribe();
      adminSub.unsubscribe();
    });
  }

  private onCallChange(call: string | null) {
    this.loadLog(call, 0, 50, [this.qsoMinDate()!, this.qsoMaxDate()!]);
  }

  onLazyLoad(event: TableLazyLoadEvent) {
    // PrimeNG may emit several lazy events during initialization; ignore bursts while one load is active.
    if (this.loading()) {
      return;
    }

    const skip = event.first ?? 0;
    const take = event.rows && event.rows > 0 ? event.rows : 50;
    const hasSortField = typeof event.sortField === 'string' && event.sortField.length > 0;
    const sortBy = hasSortField ? event.sortField as string : this.gridState.sortBy;
    const order = hasSortField
      ? (event.sortOrder === 1 ? SortDirection.Ascending : SortDirection.Descending)
      : this.gridState.sortDirection;

    this.loadLog(this._call, skip, take, this.qsoDateRange(), order, sortBy);
  }

  onDateRangeFocus(focus: boolean) {
    this.dateRangeTitle.set(focus ? 'yyyy-mm-dd - yyyy-mm-dd' : 'Date range...');
  }

  onDateRangeSearch() {
    if (!this.hasValidDateRange()) {
      Utils.showWarningMessage('Warning', 'Please select a date range', this._ntfSvc);
      return;
    }

    this.loadLog(this._call, 0, 50, this.qsoDateRange(), SortDirection.Descending, 'date', true);
  }

  private reloadLog() {
    this.loadLog(this._call, this.gridState.skip, this.gridState.take, this.qsoDateRange(), this.gridState.sortDirection, this.gridState.sortBy, true);
  }

  private loadLog(call: string | null, skip: number, take: number = 0, dateRange?: Date[], order: SortDirection = SortDirection.Descending, sortBy = 'date', forceReload = false) {
    let minDate = !dateRange || !dateRange[0] || !dateRange[1] ? this.qsoMinDate() : dateRange[0];
    let maxDate = !dateRange || !dateRange[0] || !dateRange[1] ? this.qsoMaxDate() : dateRange[1];
    const normalizedTake = take > 0 ? take : 50;
    const normalizedSortBy = sortBy || 'date';
    const signature = [
      call ?? '',
      skip,
      normalizedTake,
      order,
      normalizedSortBy,
      Utils.dateToSql(minDate!),
      Utils.dateToSql(maxDate!),
    ].join('|');

    // Skip duplicate requests unless the caller explicitly requires a refresh.
    if (!forceReload && signature === this._lastLoadSignature) {
      return;
    }

    this._lastLoadSignature = signature;
    this.loading.set(true);
    this.gridState = {skip, take: normalizedTake, sortDirection: order, sortBy: normalizedSortBy};

    this._lbSvc.getQsoSummaries(call, skip, normalizedTake, order, normalizedSortBy, [minDate!, maxDate!]).subscribe({
      next: r => {
        this.totalRecords.set(r.totalCount);
        this.logEntries.set(r.contacts);
        this.loading.set(false);
        // No ChangeDetectorRef needed! Signals automatically notify Angular
      },
      error: e => {
        this._lastLoadSignature = null;
        this.loading.set(false);
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    });
  }

  protected onExportAdif() {
    if (!this.hasValidDateRange()) {
      Utils.showWarningMessage('Warning', 'Please select a date range', this._ntfSvc);
      return;
    }

    if (this.totalRecords() === 0) {
      Utils.showWarningMessage('ADIF', 'No QSOs found for the selected date range and/or call', this._ntfSvc);
      return;
    }

    const dateRange = this.qsoDateRange();

    this.exportingAdif.set(true);

    this._lbSvc.getForAdif(this._call, this.qsoDateRange()).subscribe({
      next: r => {
        if (!r.length) {
          this.exportingAdif.set(false);
          Utils.showWarningMessage('ADIF', 'No QSOs found for the selected date range and/or call', this._ntfSvc);
          return;
        }

        const adif = adifDetailsToAdifFile(r, {call: this._call, from: dateRange[0], to: dateRange[1]});
        const blob = new Blob([adif.content], {type: 'application/octet-stream'});
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = adif.filename;
        a.click();
        URL.revokeObjectURL(url);
        this.exportingAdif.set(false);
      },
      error: e => {
        this.exportingAdif.set(false);
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    });
  }

  protected onMergeAdifFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (!input.files?.length) return;
    const file = input.files[0];
    this.adifImportLoading.set(true);

    this._lbSvc.uploadAdif(null, file).subscribe({
      next: (r: AdifImportResponseModel) => {
        const severity = r.skipped.length > 0 ? NotificationMessageSeverity.Warn : NotificationMessageSeverity.Success;
        let title = 'ADIF';
        if (r.skipped.length > 0) {
          title += ' (see console)';
          this._log.warn(`ADIF import result: Total:${r.received} Accepted:${r.accepted} Skipped:${r.skipped} Qrz:${r.qrz}`);
        }
        this._ntfSvc.addMessage(new NotificationMessageModel(severity, title, `Total:${r.received} Accepted:${r.accepted} Skipped:${r.skipped.length} Qrz:${r.qrz}`, true));
        this.reloadLog();
        this.adifImportLoading.set(false);
      },
      error: (e) => {
        this.adifImportLoading.set(false);
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    });

    input.value = '';
  }

  protected onLotwDownload() {
    this.lotwLoading.set(true);
    this._lbSvc.lotwDownload(this.lotwDate()).subscribe({
      next: r => {
        this.lotwLoading.set(false);
      },
      error: e => {
        this.lotwLoading.set(false);
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    });
  }

  onAddQso(params: QsoEditParams) {
    this.qsoEditMode = QsoEditMode.Add;
    this.qsoEditParams.set(params);
    this.qsoEditVisible.set(true);
  }

  onQsoSelect(qso: QsoSummaryModel) {
    this.qsoEditParams.set({logId: qso.id});
    this.qsoEditMode = QsoEditMode.Edit;

    if (this._authSvc.isAdmin) {
      this.qsoEditVisible.set(true);
      return;
    }

    let call = qso.operatorCallsign ?? Utils.getMyEffectiveCall(qso.date, true);
    if (qso.stationCallsign && qso.stationCallsign !== call)
      call = `${call} @ ${qso.stationCallsign}`;

    this.myCallsign.set(call);

    this.qsoDetailsVisible.set(true);
  }

  onQsoSaved(qso: any) {
    this.qsoEditVisible.set(false);

    // if (!qso.id) {
    //   this.loadLog(this._call, 0, 50, this.qsoDateRange());
    // }
  }

  private onDeleteQso(qso: QsoSummaryModel) {
    this._lbSvc.deleteQso(qso.id).subscribe({
      next: () => this.reloadLog(),
      error: e => Utils.showErrorMessage(e, this._ntfSvc, this._log)
    });
  }

  private hasValidDateRange(): boolean {
    const dateRange = this.qsoDateRange();
    return !!dateRange && !!dateRange[0] && !!dateRange[1];
  }
}
