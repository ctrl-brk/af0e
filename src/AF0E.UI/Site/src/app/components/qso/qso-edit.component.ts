import {
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  Injector,
  input,
  OnInit,
  output,
  signal,
  untracked,
  viewChild,
  ViewEncapsulation
} from '@angular/core';
import {FormBuilder, FormGroup, FormsModule, ReactiveFormsModule, Validators} from '@angular/forms';
import {toSignal} from '@angular/core/rxjs-interop';
import {NotificationService} from '../../shared/notification.service';
import {LogService} from '../../shared/log.service';
import {LogbookService} from '../../services/logbook.service';
import {InfraService} from '../../services/infra.service';
import {PotaService} from '../../services/pota.service';
import {QrzService} from '../../services/qrz.service';
import {QsoDetailModel, qsoDetailToAdif} from '../../models/qso-detail.model';
import {Utils} from '../../shared/utils';
import {NotificationMessageModel, NotificationMessageSeverity} from '../../shared/notification-message.model';
import {FloatLabelModule} from 'primeng/floatlabel';
import {InputText} from 'primeng/inputtext';
import {InputNumber} from 'primeng/inputnumber';
import {DatePicker} from 'primeng/datepicker';
import {Select} from 'primeng/select';
import {ButtonDirective} from 'primeng/button';
import {RadioButton} from 'primeng/radiobutton';
import {Textarea} from 'primeng/textarea';
import {Fieldset} from 'primeng/fieldset';
import {Tooltip} from 'primeng/tooltip';
import {AngleDoubleLeft} from '@primeicons/angular/angle-double-left';
import {Check} from '@primeicons/angular/check';
import {Plus} from '@primeicons/angular/plus';
import {Times} from '@primeicons/angular/times';
import {Bullseye} from '@primeicons/angular/bullseye';
import {callSignValidator} from '../../shared/validators';
import {BAND_OPTIONS, MODE_OPTIONS, QSL_OPTIONS, QSL_VIA_OPTIONS} from '../../shared/qso-options';
import {QrzDetailsModel} from '../../models/qrz-details.model';
import {SpaceAsTabDirective} from '../../shared/directives/space-as-tab.directive';
import {SignedNumberInputDirective} from '../../shared/directives/signed-number-input.directive';
import {PotaActivityModel} from '../../models/pota-activity.model';
import {GridTrackerLookupModel} from '../../models/gridtracker-lookup.model';
import {TableModule} from 'primeng/table';
import {DatePipe} from '@angular/common';
import {Dialog} from 'primeng/dialog';
import {Checkbox, CheckboxChangeEvent} from 'primeng/checkbox';
import {PotaActivationModel} from '../../models/pota-activation.model';
import {NewActivationFormData} from '../pota/activations/new-activation-form-data';
import {QsoEditMode} from '../../shared/qso-edit-mode.enum';
import {HamEventsService} from '../../services/ham-events.service';
import {HamEventSummaryModel} from '../../models/ham-event-summary.model';
import {Listbox} from 'primeng/listbox';

export interface QsoEditParams {
  logId?: number;
  callSign?: string;
  tune?: {
    freqHz: number;
    mode?: string;
  },
  potaActivation?: PotaActivationModel;
}

@Component({
  selector: 'app-qso-edit',
  templateUrl: './qso-edit.component.html',
  styleUrl: './qso-edit.component.scss',
  encapsulation: ViewEncapsulation.None,
  imports: [
    ReactiveFormsModule,
    FloatLabelModule,
    InputText,
    InputNumber,
    DatePicker,
    Select,
    ButtonDirective,
    Textarea,
    Fieldset,
    Tooltip,
    AngleDoubleLeft,
    Check,
    Plus,
    Times,
    Bullseye,
    SpaceAsTabDirective,
    SignedNumberInputDirective,
    FormsModule,
    TableModule,
    DatePipe,
    Dialog,
    RadioButton,
    Checkbox,
    Listbox,
  ],
})
export class QsoEditComponent implements OnInit {
  private _injector = inject(Injector);
  private _fb = inject(FormBuilder);
  private _lbSvc = inject(LogbookService);
  private _ntfSvc= inject(NotificationService);
  private _log = inject(LogService);
  private _potaSvc = inject(PotaService);
  private _qrzSvc = inject(QrzService);
  private _infraSvc = inject(InfraService);
  private _hamEventsSvc = inject(HamEventsService);
  private _callInput = viewChild<ElementRef>('callInput');
  private _rstSentInput = viewChild<ElementRef>('rstSentInput');
  private _rstRcvdInput = viewChild<ElementRef>('rstRcvdInput');
  private _rigReady = signal(false);
  private _keyerReady = signal(false);
  private _suspendRigSync = false;
  private _lastCallsign = '';
  private _prevParams: QsoEditParams = {};

  params = input.required<QsoEditParams>();
  editMode = input<QsoEditMode>(QsoEditMode.View);
  shown = input(false);
  rigReady = this._rigReady.asReadonly();
  keyerReady = this._keyerReady.asReadonly();

  editModeChange = output<boolean>();
  saved = output<any>();
  activationCreated = output<number>();
  formInit = output<{call: string, qsoCount: number, DE: {grid: string, city: string, county: string, state: string}}>();

  protected qso: QsoDetailModel = null!;
  protected qsoForm!: FormGroup;
  isEditMode = false;
  protected rcConfig: any;
  protected qsoMode = signal('');
  protected imgUrl = signal('');
  protected cwCallLabel = signal('???');
  protected cwSending = signal(false);
  protected cqSending = signal(false);
  protected cwSpeed = signal(22);
  protected callHistory = signal<GridTrackerLookupModel[]>([]);
  protected hamEvents = signal<HamEventSummaryModel[]>([]);
  protected hamEventsLoading = signal(false);
  private _hamEventsLoaded = false;
  protected cwTextVisible = signal(false);
  protected readonly QsoEditMode = QsoEditMode; //so we can use the enum value in html

  // Dropdown options
  protected modeOptions = MODE_OPTIONS;
  protected bandOptions = BAND_OPTIONS;
  protected qslOptions = QSL_OPTIONS;
  protected qslViaOptions = QSL_VIA_OPTIONS;

  protected stationInfo = {stationCall: "AF0E", cwCall: "AF|0|E", operatorCall: "AF0E", state: "CO"};

  protected f2CwMsg = signal<{def: string, alt: string, ctl: string, f6: string}>({def: 'R 73 ee', alt: '', ctl: 'R 73 de AF0E', f6: ''});
  protected f3CwMsg = signal<{def: string, alt: string, ctl: string, f6: string}>({def: '', alt: '', ctl: '', f6: ''});
  protected f1Title = `cq POTA de ${this.stationInfo.cwCall} ${this.stationInfo.cwCall} k`;
  protected f2Title = computed(() => `${this.f2CwMsg().def}\n${this.f2CwMsg().alt} [alt]\n${this.f2CwMsg().ctl.replaceAll('0', 'Ø')} [ctl]`);
  protected f3Title = computed(() => {return `${this.f3CwMsg().def.replaceAll('|', '')} k\n${this.f3CwMsg().alt.replaceAll('|', '')} k [alt]\n${this.f3CwMsg().ctl.replaceAll('|', '')} k [ctl]\n${this.f3CwMsg().f6.replaceAll('|', '')} k [F6]`.replaceAll('0', 'Ø');});
  protected f8Title = '?\nAGN? [alt]';

  ngOnInit(): void {
    this._infraSvc.getConfig().subscribe({
      next: (r: any) => this.rcConfig = r
    });

    this.initializeForm();
    this.setEffects();
  }

  private setEffects(inj: {injector: Injector} = {injector: this._injector}) {
    const callSignal = toSignal<string>(this.qsoForm.get('call')!.valueChanges, inj);
    const freqSignal = toSignal(this.qsoForm.get('freq')!.valueChanges, inj);
    const modeSignal = toSignal<string>(this.qsoForm.get('mode')!.valueChanges, inj);
    const rstSentSignal = toSignal<string>(this.qsoForm.get('rstSent')!.valueChanges, inj);
    const stateSignal = toSignal<string>(this.qsoForm.get('state')!.valueChanges, inj);
    const myStateSignal = toSignal<string>(this.qsoForm.get('myState')!.valueChanges, inj);
    const nameSignal = toSignal<string>(this.qsoForm.get('name_fmt')!.valueChanges, inj);
    const filterSignal = toSignal(this.qsoForm.get('radioFilter')!.valueChanges, inj);

    effect(() => {
      const p = this.params();
      if (!p.logId || p.logId !== this._prevParams.logId || p.callSign !== this._prevParams.callSign)
        this.handleLogIdOrCallChange(p);

      if (p.potaActivation?.id !== this._prevParams.potaActivation?.id)
        this.handlePotaActivationChange(p);

      if (p.tune && p.tune.freqHz !== this._prevParams.tune?.freqHz)
        this.tuneRig(p.tune.freqHz, p.tune.mode);

      this._prevParams = {...p};
    }, inj);

    effect(() => {
      const call = callSignal();
      this.cwCallLabel.set(call ? call.toUpperCase() : '???');
    }, inj);

    effect(() => {
      const mode = modeSignal();
      this.qsoMode.set(mode || '');
      if (mode)
        this.adjustRstForMode(mode);
    }, inj);

    effect(() => {
      this.setExchangeText(rstSentSignal()!, stateSignal()!, nameSignal()!, myStateSignal()!);
    }, inj);

    effect(() => {
      const ctrl = this.qsoForm.get('radioFilter')!;
      // Keep signal reads to retrigger this effect when either field changes.
      freqSignal();
      modeSignal();
      const freq = this.qsoForm.get('freq')?.value;
      const mode = this.qsoForm.get('mode')?.value;

      if (freq && mode) {
        if (!ctrl.value)
          ctrl.setValue('1', { emitEvent: false });
        ctrl.enable({ emitEvent: false });
      }
      else
        ctrl.disable({ emitEvent: false });
    }, inj);

    effect(() => {
      if (this._suspendRigSync || !this._rigReady()) return;

      let freq = this.qsoForm.get('freq')?.value;
      let mode = this.qsoForm.get('mode')?.value;
      const filter = parseInt(filterSignal());

      if (!freq || !mode) return;

      if (mode === "SSB") {
        freq = parseInt(freq);
        mode = freq <= 4000000 || (freq >= 7000000 && freq <= 7300000) ? "LSB" : "USB";
      }

      this._infraSvc.setRigStatus(freq, mode, filter).subscribe({
        error: e => Utils.showErrorMessage(e, this._ntfSvc, this._log)
      });
    }, inj);

    effect(() => {
      if (this.shown()) {
        this.checkInfraAccess();
        this.setCallFocus(true);
        this.imgUrl.set('');
        this.cwSpeed.set(22);
      }
      else
        this._prevParams = {};
    }, inj);
  }

  private initializeForm() {
    const defaults = this.getDefaultFormValues();

    this.qsoForm = this._fb.group({
      id: [defaults.id],
      date: [Utils.getCurrentUtcDate(), Validators.required],
      call: [defaults.call, [Validators.required, callSignValidator()]],
      band: [defaults.band, Validators.required],
      county: [defaults.country, Validators.maxLength(32)],
      state: [defaults.state, Validators.maxLength(2)],
      country: [defaults.country, Validators.maxLength(64)],
      freq: [defaults.freq, [Validators.required, Validators.min(1.8), Validators.max(450000000)]],
      grid: [defaults.grid, Validators.pattern(/^[A-R]{2}[0-9]{2}([A-X]{2})?$/i)],
      mode: [defaults.mode, Validators.required],
      bandRx: [defaults.bandRx],
      freqRx: [defaults.freqRx, [Validators.min(1.8), Validators.max(450000000)]],
      satName: [defaults.satName, Validators.maxLength(64)],
      satMode: [defaults.satMode, Validators.maxLength(64)],
      propMode: [defaults.propMode, Validators.maxLength(16)],
      rstSent: [defaults.rstSent, Validators.pattern(/^[+-]?[0-9]{2,3}$/)],
      rstRcvd: [defaults.rstRcvd, Validators.pattern(/^[+-]?[0-9]{2,3}$/)],
      name_fmt: [defaults.name_fmt, Validators.maxLength(128)],
      cqZone: [defaults.cqZone, Validators.pattern(/^[0-9]{1,2}$/)],
      ituZone: [defaults.ituZone, Validators.pattern(/^[0-9]{1,2}$/)],
      dxcc: [defaults.dxcc, Validators.pattern(/^[0-9]{1,3}$/)],
      myCity: [defaults.myCity, Validators.maxLength(32)],
      myCounty: [defaults.myCounty, Validators.maxLength(32)],
      myState: [defaults.myState, Validators.maxLength(2)],
      myCountry: [defaults.myCountry, Validators.maxLength(64)],
      myCqZone: [defaults.myCqZone, Validators.pattern(/^[0-9]{1,2}$/)],
      myItuZone: [defaults.myItuZone, Validators.pattern(/^[0-9]{1,2}$/)],
      myGrid: [defaults.myGrid, Validators.pattern(/^[A-R]{2}[0-9]{2}([A-X]{2})?$/i)],
      stationCallsign: [defaults.stationCallsign, [Validators.required, callSignValidator()]],
      operatorCallsign: [defaults.operatorCallsign, [Validators.required, callSignValidator()]],
      qslSent: [defaults.qslSent],
      qslSentDate: [defaults.qslSentDate],
      qslSentVia: [defaults.qslSentVia],
      qslRcvd: [defaults.qslRcvd],
      qslRcvdDate: [defaults.qslRcvdDate],
      qslRcvdVia: [defaults.qslRcvdVia],
      qslVia: [defaults.qslVia],
      comment: [defaults.comment, Validators.maxLength(4000)],
      siteComment: [defaults.siteComment, Validators.maxLength(64)],
      hamEventIds: [defaults.hamEventIds],
      radioFilter: [defaults.radioFilter],
    });
  }

  private adjustRstForMode(mode: string) {
    if (!mode) return;

    const rstSentControl = this.qsoForm.get('rstSent');
    const rstRcvdControl = this.qsoForm.get('rstRcvd');

    const rstRcvdValue = rstRcvdControl?.value?.trim() || '';
    const rstSentValue = rstSentControl?.value?.trim() || '';

    if (mode === 'CW') {
      // For CW: if empty or "59", set to "599"
      if (rstRcvdValue === '' || rstRcvdValue === '59') {
        rstRcvdControl?.setValue('599', { emitEvent: false });
      }
      if (rstSentValue === '' || rstSentValue === '59') {
        rstSentControl?.setValue('599', { emitEvent: false });
      }
    } else if (mode === 'SSB') {
      // For SSB: if empty or "599", set to "59"
      if (rstRcvdValue === '' || rstRcvdValue === '599') {
        rstRcvdControl?.setValue('59', { emitEvent: false });
      }
      if (rstSentValue === '' || rstSentValue === '599') {
        rstSentControl?.setValue('59', { emitEvent: false });
      }
    }
  }

  private setExchangeText(rstSent: string, state: string, name: string, myState: string) {
    let greet = Utils.getTimeOfDay(state) + Utils.extractNameOrNickname(name);
    const rst = rstSent ? rstSent.replaceAll('9', 'n') : '5nn';

    const f2CwText = {...untracked(() => this.f2CwMsg())};
    const f3CwText = {...untracked(() => this.f3CwMsg())};

    f2CwText.alt = `R ${greet} 73 ee`;
    this.f2CwMsg.set(f2CwText);

    let stationState = myState;
    stationState = `${stationState.charAt(0)}|${stationState.charAt(1)}`;

    if (this.editMode() === QsoEditMode.PotaHuntingAdd) {
      f3CwText.def = `R TU ${rst} ${stationState}`;
      f3CwText.alt = `R ${greet} UR ${rst} ${stationState}`;
      f3CwText.ctl = `R TU ${rst} ${rst} ${stationState} ${stationState}`;
      f3CwText.f6 = '';

      this.f3CwMsg.set(f3CwText);
    }
    else if (this.editMode() === QsoEditMode.PotaActivatingAdd) {
      const call = this.cwCallLabel() ? this.cwCallLabel() : '';

      f3CwText.def = `${call} TU ${rst} ${stationState}`;
      f3CwText.alt = `${call} ${greet} UR ${rst} ${stationState}`;
      f3CwText.ctl = `${call} TU ${rst} ${rst} ${stationState} ${stationState}`;
      f3CwText.f6 = `TU ${rst} ${stationState}`;

      this.f3CwMsg.set(f3CwText);
    }
    else if (this.editMode() === QsoEditMode.Add) {
      f3CwText.def = `TU ${rst}`;
      f3CwText.alt = '';
      f3CwText.ctl = '';
      f3CwText.f6 = '';

      this.f3CwMsg.set(f3CwText);
    }
  }

  private onQsoChange(id: number) {
    this._lbSvc.getQso(id).subscribe({
      next: (r: QsoDetailModel) => {
        this.qso = r;
        this.qsoForm.patchValue({
          ...r,
          date: Utils.utcStringToDate(r.date),
          qslSentDate: Utils.utcStringToDate(r.qslSentDate),
          qslRcvdDate: Utils.utcStringToDate(r.qslRcvdDate),
        });
        this.qsoForm.markAsPristine();
      },
      error: e => Utils.showErrorMessage(e, this._ntfSvc, this._log)
    });
  }

  protected normalizeFreqAndMode(){
    const freq = this.qsoForm.get('freq')?.value;

    if (!freq || freq < 1.8 || freq > 450000000) return;

    let freq1 = freq;
    if (freq < 1000) freq1 *= 1000000;
    else if (freq < 1000000) freq1 *= 1000;
    if (freq1 !== freq)
      this.qsoForm.get('freq')?.setValue(freq1, { emitEvent: false });

    this.qsoForm.get('band')?.setValue(Utils.getBandFromFrequency(freq1), {emitEvent: false});
  }

  protected setCurrentDateTime() {
    this.qsoForm.get('date')?.setValue(Utils.getCurrentUtcDate());
    this.qsoForm.markAsDirty();
  }

  onCallBlur() {
    const callControl = this.qsoForm.get('call');
    if (!callControl || callControl.invalid)
      return;

    const callSign = (callControl.value || '').trim();
    if (!callSign)
      return;

    if (this._lastCallsign == callSign.toLowerCase())
      return;

    this.emitFormInit();
    this._lastCallsign = callSign.toLowerCase();

    if (this.editMode() === QsoEditMode.PotaHuntingAdd) {
      this._potaSvc.getActivityByCall(callSign).subscribe({
        next: (r) => {
          if (!r.active)
            this.getRadioStatus();
          else
            this.populatePotaDetails(r);
        },
        error: e => Utils.showErrorMessage(e, this._ntfSvc, this._log)
      });
    }

    if (this.editMode() === QsoEditMode.PotaActivatingAdd) {
      this._potaSvc.getActivityByCall(callSign).subscribe({
        next: (r) => {
          if (r.active)
            this._ntfSvc.addMessage(new NotificationMessageModel(NotificationMessageSeverity.Info, 'P2P', `${r.parkNum} - ${r.location}`));
        },
        error: e => Utils.showErrorMessage(e, this._ntfSvc, this._log)
      });
    }

    this.imgUrl.set('progress.gif');
    this._qrzSvc.lookup(callSign).subscribe({
      next: (r) => {
          this.populateQrzDetails(r);
        // @ts-ignore
        setTimeout(() => this._rstSentInput().nativeElement.select(), 1);
      },
      error: e => {
        if (e.status !== 404)
          Utils.showErrorMessage(e, this._ntfSvc, this._log);
        else {
          this.imgUrl.set('question.jpg');
          // @ts-ignore
          setTimeout(() => this._rstSentInput().nativeElement.select(), 1);
        }
      }
    });

    this._lbSvc.getGridTrackerLog(callSign).subscribe({
      next: (r) => { this.callHistory.set(r); this.emitFormInit(); },
      error: e => Utils.showErrorMessage(e, this._ntfSvc, this._log)
    });
  }

  protected onCallKeyDown(event: KeyboardEvent) {
    // Handle Tab key - trigger lookup
    if (event.key === 'Tab') {
      this.onCallBlur();
    }
  }

  protected onRstSentInput() {
    const mode = this.qsoForm.get('mode')?.value as string;
    const rst: string = this.qsoForm.get('rstSent')?.value || '';
    const targetLength = (mode === 'CW' || mode.startsWith('FT')) ? 3 : 2;
    if (rst.length === targetLength) {
      const el = this._rstRcvdInput()?.nativeElement;
      if (el) { el.focus(); el.select(); }
    }
  }

  private populatePotaDetails(r: PotaActivityModel) {
    if (!r.active)
      return;

    this.qsoForm.get('comment')?.setValue(`POTA ${r.parkNum}`);
    this.qsoForm.get('freq')?.setValue(r.freqHz);
    this.qsoForm.get('mode')?.setValue(r.mode);
    this.qsoForm.get('band')?.setValue(Utils.getBandFromFrequency(r.freqHz), {emitEvent: false});
    this.qsoForm.get('grid')?.setValue(r.grid);

    const locations = r.location?.split(',');
    const location = locations?.[0];
    if (location?.startsWith('US') || location?.startsWith('CA')) {
      this.qsoForm.get('state')?.setValue(location.substring(3));
    }

    this.qsoForm.markAsDirty();
  }

  private populateQrzDetails(r: QrzDetailsModel) {
    this.imgUrl.set(r.image ? r.image : 'https://static.qrz.com/static/qrz/qrz_com.svgz');

    if (this.editMode() === QsoEditMode.Edit) return;

    const name_fmt = r.name_fmt || '';
    const country = r.country || '';
    const grid = r.grid || '';
    const county = r.county || '';
    const state = r.state || '';
    const cqzone = r.cqzone || '';
    const ituzone = r.ituzone || '';
    const dxcc = r.dxcc || '';

    this.qsoForm.get('name_fmt')?.setValue(name_fmt);
    this.qsoForm.get('country')?.setValue(country);

    if (this.editMode() !== QsoEditMode.PotaHuntingAdd) {
      this.qsoForm.get('county')?.setValue(county);
      this.qsoForm.get('grid')?.setValue(grid);
      this.qsoForm.get('state')?.setValue(state);
    }

    this.qsoForm.get('cqZone')?.setValue(cqzone);
    this.qsoForm.get('ituZone')?.setValue(ituzone);
    this.qsoForm.get('dxcc')?.setValue(dxcc);

    this.qsoForm.markAsDirty();
  }

  private initializeNewQso(keepFreq: boolean) {
    const freq = this.qsoForm.get('freq')?.value;
    const band = this.qsoForm.get('band')?.value;
    const mode = this.qsoForm.get('mode')?.value;
    // const rstSent = this.qsoForm.get('rstSent')?.value;
    // const rstRcvd = this.qsoForm.get('rstRcvd')?.value;
    const myGrid = this.qsoForm.get('myGrid')?.value;
    const myCity = this.qsoForm.get('myCity')?.value;
    const myCounty = this.qsoForm.get('myCounty')?.value;
    const myState = this.qsoForm.get('myState')?.value;

    this._suspendRigSync = true;
    try {
      if (keepFreq) {
        // Avoid full reset in keepFreq mode so radio settings (including filter) stay untouched.
        // This prevents rig status sync from being retriggered while saving during TX.
        const defaults = this.getDefaultFormValues();
        this.qsoForm.patchValue({
          ...defaults,
          freq,
          band,
          mode,
          radioFilter: this.qsoForm.get('radioFilter')?.value,
        });

        const rst = mode === 'CW' ? '599' : '59';
        this.qsoForm.get('rstSent')?.setValue(rst);
        this.qsoForm.get('rstRcvd')?.setValue(rst);
        this.qsoForm.get('myGrid')?.setValue(myGrid);
        this.qsoForm.get('myCity')?.setValue(myCity);
        this.qsoForm.get('myCounty')?.setValue(myCounty);
        this.qsoForm.get('myState')?.setValue(myState);
      } else {
        // Reset form to default values for new QSO
        // First reset without values to clear the form state
        this.qsoForm.reset();
        // Then patch with default values to ensure dropdowns work properly
        this.qsoForm.patchValue(this.getDefaultFormValues());
      }
    } finally {
      this._suspendRigSync = false;
    }

    this.callHistory.set([]);

    this.qsoForm.markAsPristine();
    this.emitFormInit();
  }

  sendCw(text: string, k = false, updateUi = true, repeat: number|null = null, repeatDelaySeconds: number|null = null) {
    if (!this._keyerReady())
      return;

    let timeToSend = 0;
    this.cqSending.set(false);
    this.cwSending.set(true);

    text = `${text}${k ? ' K' : ''}`;

    if (updateUi)
      timeToSend = Utils.calculateMorseTime(text, this.cwSpeed());

    this._infraSvc.sendCw(this.escapeCw(text), this._rigReady(), this.cwSpeed(), repeat, repeatDelaySeconds).subscribe({
      next: (r) => {
        if (r.split && !r.sent) {
          Utils.showWarningMessage('SPLIT ON!', "Split is on. Send again.", this._ntfSvc);
          return;
        }
        if (updateUi)
          setTimeout(() => this.checkKeyerStatus(), timeToSend);
        else
          this.cwSending.set(false);
      },
      error: e => {
        this.cwSending.set(false);
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    });
  }

  protected sendPotaCq(startCq: boolean) {
    if (!startCq && !this.cqSending()) return;

    this.sendCw(`CQ POTA DE ${this.stationInfo.cwCall} ${this.stationInfo.cwCall} K`, false, false, 50, 5);
    this.cqSending.set(true);
  }

  stopCw() {
    this.cqSending.set(false);

    this._infraSvc.cancelCw().subscribe({
      next: () => {
        this.cwSending.set(false);
      },
      error: e => {
        this.cwSending.set(false);
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    })
  }

  protected getRadioStatus(healthOnly = false) {
    if (!healthOnly && !this._rigReady()) return;

    // Hydrating form fields from rig state can trigger value/effect cascades.
    // Suspend outbound rig sync here to avoid echoing /radio/status back to infra.
    this._suspendRigSync = true;
    this._infraSvc.getRigStatus().subscribe({
      next: r => {
        try {
          this._rigReady.set(r.ok);
          if (healthOnly && !this.params().potaActivation)
            return;

          this.qsoForm.get('freq')?.setValue(r.frequencyHz, { emitEvent: false });
          this.qsoForm.get('band')?.setValue(Utils.getBandFromFrequency(r.frequencyHz), {emitEvent: false});
          // Keep mode events enabled so dependent UI logic (e.g. RST defaults) still runs.
          this.qsoForm.get('mode')?.setValue(r.mode);
        } finally {
          // Re-enable normal rig sync after hydration completes.
          this._suspendRigSync = false;
        }
      },
      error: e => {
        this._suspendRigSync = false;
        this._rigReady.set(false);
        if (!healthOnly)
          Utils.showErrorMessage(e, this._ntfSvc, this._log)
      }
    });
  }

  private checkKeyerStatus(healthOnly = false) {
    if (!healthOnly && !this._keyerReady()) return;

    this._infraSvc.getKeyerStatus().subscribe({
      next: (r) => {
        if (healthOnly) {
          this._keyerReady.set(r.ok);
          return;
        }
        if (r.busy) {
          setTimeout(() => this.checkKeyerStatus(), 1000);
          return;
        }
        this.cwSending.set(false);
      },
      error: e => {
        this.cwSending.set(false);
        this._keyerReady.set(false);
        if (!healthOnly)
          Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    })
  }

  private checkInfraAccess() {
    this._infraSvc.getHealth().subscribe({
      next: r => {
        if (!r.ok) {
          this._rigReady.set(false);
          this._keyerReady.set(false);
        }
        else {
          this.checkKeyerStatus(true);
          this.getRadioStatus(true);
        }
      },
      error: () => {
        this._rigReady.set(false);
        this._keyerReady.set(false);
      }
    });
  }

  protected setNoiseReduction(event: CheckboxChangeEvent) {
    this._infraSvc.setNoiseReduction(event.checked).subscribe({
      error: e => {
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    })
  }

  protected setNoiseBlanket(event: CheckboxChangeEvent) {
    this._infraSvc.setNoiseBlanket(event.checked).subscribe({
      error: e => {
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    })
  }

  protected setAttenuator(event: CheckboxChangeEvent) {
    this._infraSvc.setAttenuator(event.checked).subscribe({
      error: e => {
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    })
  }

  protected setAudioPeakFilter(event: CheckboxChangeEvent) {
    this._infraSvc.setAudioPeakFilter(event.checked).subscribe({
      error: e => {
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    })
  }

  protected setZeroBeat() {
    this._infraSvc.setZeroBeat().subscribe({
      error: e => {
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    })
  }

  protected onEventsCollapsedChange(collapsed: boolean) {
    if (collapsed || this._hamEventsLoaded || this.hamEventsLoading())
      return;

    this.hamEventsLoading.set(true);
    this._hamEventsSvc.getEvents(null).subscribe({
      next: events => {
        this.hamEvents.set(events);
        this._hamEventsLoaded = true;
        this.hamEventsLoading.set(false);
      },
      error: e => {
        this.hamEventsLoading.set(false);
        Utils.showErrorMessage(e, this._ntfSvc, this._log);
      }
    });
  }

  onSave() {
    if (this.qsoForm.invalid) {
      const errors = Object.keys(this.qsoForm.controls).map(key => {
         return {
           name: key,
           errors: this.qsoForm.get(key)?.errors,
         }
      }).filter(x => x.errors != null);

      this._log.warn('Form validation failed', errors);

      this._ntfSvc.addMessage(
        new NotificationMessageModel(
          NotificationMessageSeverity.Warn,
          'Validation Error',
          'See console for details'
        )
      );
      this.markAllAsTouched();
      return;
    }

    // Convert date fields to UTC strings for API submission
    const formValue = {
      ...this.qsoForm.value,
      date: Utils.dateToUtcString(this.qsoForm.value.date),
      qslSentDate: Utils.dateToUtcString(this.qsoForm.value.qslSentDate),
      qslRcvdDate: Utils.dateToUtcString(this.qsoForm.value.qslRcvdDate),
    };

    formValue.call = formValue.call.toUpperCase();
    formValue.state = formValue.state?.toUpperCase();

    let activationId = this.params().potaActivation?.id || 0;

    if (this.isEditMode) {
      if (activationId > 0) {
        this._infraSvc.saveAdif(qsoDetailToAdif(formValue)).subscribe({
          error: e => Utils.showErrorMessage(e, this._ntfSvc, this._log)
        });
      }

      this._lbSvc.updateQso(formValue).subscribe({
        next: () => {
          this.saved.emit(formValue);
        },
        error: e => { Utils.showErrorMessage(e, this._ntfSvc, this._log); }
      });

      return;
    }

    let qsoCreated = false;

    if (activationId > 0) {
      this._infraSvc.saveAdif(qsoDetailToAdif(formValue)).subscribe({
        error: e => Utils.showErrorMessage(e, this._ntfSvc, this._log)
      });

      qsoCreated = this.isNewActivationDay(formValue);
    }

    if (qsoCreated)
      return;

    this.createQso(formValue, activationId, true);
  }

  private isNewActivationDay(formValue: any): boolean {
    const act = this.params().potaActivation!;
    const actDay = act.startDate.getDate(); //treats date as local, but the value is in UTC
    const qsoDate = Utils.utcStringToDate(formValue.date);

    if (actDay === qsoDate!.getDate()) return false; //same day, same activation

    const newAct:NewActivationFormData = {
      prevDayActivationId: act.id,
      parkNumber: act.parkNum,
      grid: act.grid,
      county: act.county,
      state: act.state,
      lat: act.lat ? act.lat!.toString() : '',
      lon: act.long ? act.long!.toString() : '',
      stationCallsign: this.stationInfo.stationCall,
      operatorCallsign: this.stationInfo.operatorCall,
      startDate: formValue.date
    };

    this._potaSvc.createActivation(newAct).subscribe({
      next: (id: number) => {
        this.activationCreated.emit(id);
        this.createQso(formValue, id, false);
        this._ntfSvc.addMessage(new NotificationMessageModel(NotificationMessageSeverity.Info, 'Activation Created', 'New activation day'));
      },
      error: (e) => Utils.showErrorMessage(e, this._ntfSvc, this._log)
    });

    return true;
  }

  private createQso(formValue: any, activationId: number, emitSaved: boolean) {
    this._lbSvc.createQso(activationId > 0 ? activationId : null, formValue).subscribe({
      next: (q) => {
        if (this.params().potaActivation) {
          this.initializeNewQso(true);
          this.setCallFocus(false);
        }
        if (emitSaved)
          this.saved.emit(q);
      },
      error: e => { Utils.showErrorMessage(e, this._ntfSvc, this._log); }
    });
  }

  onClear(keepFreq: boolean) {
    if (this.isEditMode && this.qso) {
      // In edit mode, reset to original values
      this.qsoForm.patchValue({
        ...this.qso,
        date: Utils.utcStringToDate(this.qso.date),
        qslSentDate: Utils.utcStringToDate(this.qso.qslSentDate),
        qslRcvdDate: Utils.utcStringToDate(this.qso.qslRcvdDate),
      });

      this.qsoForm.markAsPristine();
    } else {
      // In creation mode, reset to an empty form
      this.initializeNewQso(keepFreq);
    }

    this.callHistory.set([]);
    this._lastCallsign = '';
    this.imgUrl.set('');
    this.setCallFocus(false);
  }

  private getDefaultFormValues() {
    const act = this.params().potaActivation;

    return {
      id: 0,
      date: Utils.getCurrentUtcDate(),
      call: '',
      band: '',
      country: '',
      county: '',
      state: '',
      freq: undefined,
      grid: '',
      mode: '',
      bandRx: '',
      freqRx: undefined,
      satName: '',
      satMode: '',
      propMode: '',
      rstSent: '',
      rstRcvd: '',
      name_fmt: '',
      cqZone: '',
      ituZone: '',
      dxcc: '',
      myCity: act != undefined ? act.city : 'Broomfield',
      myCounty: act != undefined ? act.county : 'Broomfield',
      myState: act != undefined ? act.state : 'CO',
      myCountry: 'United States',
      myCqZone: '4',
      myItuZone: '7',
      myGrid:  act != undefined ? act.grid : 'DM79lw',
      stationCallsign: this.stationInfo.stationCall || 'AF0E',
      operatorCallsign: this.stationInfo.operatorCall || this.stationInfo.stationCall || 'AF0E',
      qslSent: 'N',
      qslSentDate: null,
      qslSentVia: null,
      qslRcvd: 'N',
      qslRcvdDate: null,
      qslRcvdVia: null,
      qslVia: null,
      comment: act?.parkNum ? `POTA activation ${act.parkNum} (${Utils.abbreviateParkName(act.parkName)})` : '',
      siteComment: '',
      hamEventIds: [],
      radioFilter: {value: '1', disabled: true}
    };
  }

  private markAllAsTouched() {
    Object.keys(this.qsoForm.controls).forEach(key => {
      this.qsoForm.get(key)?.markAsTouched();
    });
  }

  private setCallFocus(select: boolean) {
    const callInputEl = this._callInput();

    if (callInputEl?.nativeElement) {
      setTimeout(() => {
        callInputEl.nativeElement.focus();
        if (select)
          callInputEl.nativeElement.select();
      }, 100);
    }
  }

  isFieldInvalid(fieldName: string): boolean {
    const field = this.qsoForm.get(fieldName);
    return !!(field && field.invalid && (field.dirty || field.touched));
  }

  getErrorMessage(fieldName: string): string {
    const field = this.qsoForm.get(fieldName);
    if (!field || !field.errors) return '';
    if (field.errors['required']) return 'This field is required';
    if (fieldName === 'call' && field.errors['callSignInvalid']) return field.errors['callSignInvalid'].message;
    if (fieldName === 'call' && field.errors['callSignTooShort']) return field.errors['callSignTooShort'].message;
    if (fieldName === 'call' && field.errors['callSignNoDigit']) return field.errors['callSignNoDigit'].message;
    if (fieldName === 'call' && field.errors['callSignTooManySlashes']) return field.errors['callSignTooManySlashes'].message;
    if (fieldName === 'call' && field.errors['callSignEmptyPart']) return field.errors['callSignEmptyPart'].message;
    if (field.errors['pattern']) {
      if (fieldName === 'grid' || fieldName === 'myGrid') return 'Invalid grid square format (e.g., DN70, DN70ab)';
      if (fieldName === 'rstSent' || fieldName === 'rstRcvd') return 'RST must be 2-3 digits, optionally with +/- prefix (e.g., 59, +599, -73)';
    }
    if (field.errors['min']) return `Minimum value is ${field.errors['min'].min}`;
    if (field.errors['max']) return `Maximum value is ${field.errors['max'].max}`;
    if (field.errors['maxlength']) {
      const limit = field.errors['maxlength'].requiredLength;
      if (fieldName === 'name_fmt') return `Name exceeds ${limit} characters.`;
      if (fieldName === 'county') return `County exceeds ${limit} characters.`;
      if (fieldName === 'state') return `State exceeds ${limit} characters.`;
      if (fieldName === 'country') return `Country exceeds ${limit} characters.`;
      if (fieldName === 'qslVia') return `QSL info exceeds ${limit} characters.`;
      if (fieldName === 'siteComment') return `Site Comment exceeds ${limit} characters.`;
      if (fieldName === 'comment') return `Comment exceeds ${limit} characters.`;
      return `Maximum length is ${limit} characters.`;
    }
    return 'Invalid value';
  }

  protected onKeyDown($event: KeyboardEvent) {
    let handled = false;

    switch ($event.key) {
      case 'F9':
        $event.preventDefault();
        $event.stopPropagation();
        this.onClear(true);
        return;
      case 'Enter':
        if ($event.ctrlKey) {
          this.onSave();
          $event.preventDefault();
          $event.stopPropagation();
          return;
        }
    }

    if (this.qsoMode() !== 'CW') return;

    switch ($event.key) {
      case 'F1':
        if (this.editMode() !== QsoEditMode.PotaActivatingAdd) break;
        handled = true;
        $event.preventDefault();
        if (this.cqSending())
          this.stopCw();
        else
          this.sendPotaCq(true);
        break;
      case 'F2':
        handled = true;
        $event.preventDefault();
        if ($event.altKey)
          this.sendCw(this.f2CwMsg().alt);
        else if ($event.ctrlKey)
          this.sendCw(this.f2CwMsg().ctl);
        else
          this.sendCw(this.f2CwMsg().def);
        break;
      case 'F3':
        handled = true;
        $event.preventDefault();
        if (this.cwCallLabel() === '???') break;

        if ($event.altKey)
          this.sendCw(this.f3CwMsg().alt, true);
        else if ($event.ctrlKey)
          this.sendCw(this.f3CwMsg().ctl, true)
        else
          this.sendCw(this.f3CwMsg().def, true)
        break;
      case 'F4':
        handled = true;
        $event.preventDefault();
        if ($event.altKey)
          this.sendCw(`DE ${this.stationInfo.cwCall}`);
        else
          this.sendCw(this.stationInfo.cwCall);
        break;
      case 'F5':
        handled = true;
        $event.preventDefault();
        if (this.cwCallLabel() !== '???')
          this.sendCw(this.cwCallLabel());
        break;
      case 'F6':
        handled = true;
        $event.preventDefault();
        if (this.f3CwMsg().f6 !== '' && this.cwCallLabel() !== '???')
          this.sendCw(this.f3CwMsg().f6, true);
        break;
      case 'F8':
        handled = true;
        $event.preventDefault();
        if ($event.altKey)
          this.sendCw('AGN?');
        else
          this.sendCw('?');
        break;
      case 'K': case 'k': case 'Л': case 'л':
        if ($event.ctrlKey) {
          handled = true;
          this.cwTextVisible.set(true);
        }
        break;
      case 'D': case 'd': case 'В': case 'в':
        if ($event.ctrlKey) {
          handled = true;
          this.sendCw('DE', false, false);
        }
        break;
      case 'E': case 'e': case 'У': case 'у':
        if ($event.ctrlKey) {
          handled = true;
          this.sendCw('E|E', false, false);
        }
        break;
      case 'R': case 'r': case 'К': case 'к':
        if ($event.ctrlKey) {
          handled = true;
          this.sendCw('RRR', false, false);
        }
        break;
      case 'Escape':
        if (this.cwSending() || this.cqSending()) {
          handled = true;
          this.stopCw();
        }

        if (this.editMode() === QsoEditMode.PotaActivatingAdd && this.qsoForm.get('call')?.value !== '')
          handled = true;

        if (!handled) return;
        break;
      case 'PageDown':
        handled = true;
        let speed = this.cwSpeed();
        if (speed <= 10) return;
        this.cwSpeed.set(speed - 2);
        break;
      case 'PageUp':
        handled = true;
        let speed1 = this.cwSpeed();
        if (speed1 >= 32) return;
        this.cwSpeed.set(speed1 + 2);
        break;
      default:
        if (this.cqSending() && /^[a-z0-9]$/i.test($event.key)) //alphanumeric only
          this.stopCw();
        break;
    }

    if (handled) {
      $event.preventDefault();
      $event.stopPropagation();
    }
  }

  protected onCwKeyDown($event: KeyboardEvent) {
    const isValid = /^[a-zA-Z0-9\/]$/.test($event.key);
    if (!isValid) return;
    this.sendCw($event.key, false, false);
  }

  private emitFormInit() {
    this.formInit.emit({
      call: (this.qsoForm.get('call')?.value || '').toUpperCase(),
      qsoCount: this.callHistory().length,
      DE: {
        grid: this.qsoForm.get('myGrid')?.value || '',
        city: this.qsoForm.get('myCity')?.value || '',
        county: this.qsoForm.get('myCounty')?.value || '',
        state: this.qsoForm.get('myState')?.value || '',
      }
    });
  }

  private handleLogIdOrCallChange(p: QsoEditParams) {
    untracked(() => {
      if (p.logId || 0 > 0) {
        this.isEditMode = true;
        this.editModeChange.emit(true);
        this.onQsoChange(p.logId!);
      } else {
        this.isEditMode = false;
        this.editModeChange.emit(false);
        this.initializeNewQso(false);

        if (p.callSign) {
          this.qsoForm.patchValue({call: p.callSign});
          this.emitFormInit();
        }
      }
    });
  }

  private handlePotaActivationChange(p: QsoEditParams) {
    const act: PotaActivationModel = p.potaActivation!;
    const stationCall = act.stationCallsign?.trim() || 'AF0E';
    const operatorCall = act.operatorCallsign?.trim() || stationCall;
    const state = act.state?.trim() || 'CO';

    this.stationInfo = {stationCall, cwCall: stationCall === 'AF0E' ? 'AF|0|E' : this.escapeCw(stationCall), operatorCall, state};

    this.qsoForm.patchValue({
      stationCallsign: stationCall,
      operatorCallsign: operatorCall,
      myCity: act.city,
      myCounty: act.county,
      myState: act.state,
      comment: `POTA activation ${act.parkNum} (${Utils.abbreviateParkName(act.parkName)})`,
      },
      {emitEvent: false}
    );

    //not sure if this is needed anymore since I added myState signal to generate CW messages
    this.f1Title = `cq POTA de ${stationCall} ${stationCall} k`.replaceAll('0', 'Ø');
    this.f2CwMsg.set({def: 'R 73 ee', alt: '', ctl: `R 73 de ${stationCall}`, f6: ''});
  }

   private tuneRig(freqHz: number, mode: string | undefined) {
     this.qsoForm.get('freq')?.setValue(freqHz);
     this.qsoForm.get('mode')?.setValue(mode);
     this.normalizeFreqAndMode();

     this.checkKeyerStatus(true)
     this.getRadioStatus(true);
   }

   private escapeCw(text: string): string {
    return text.replaceAll('/', '//');
   }

   protected onQslRcvdChange() {
     // Populate qslRcvdDate with current UTC date if empty
     const qslRcvdDateControl = this.qsoForm.get('qslRcvdDate');
     if (qslRcvdDateControl && !qslRcvdDateControl.value) {
       qslRcvdDateControl.setValue(Utils.getCurrentUtcDate());
     }

     // Populate qslRcvdVia with "Bureau" (value "B") if empty
     const qslRcvdViaControl = this.qsoForm.get('qslRcvdVia');
     if (qslRcvdViaControl && !qslRcvdViaControl.value) {
       qslRcvdViaControl.setValue('B');
     }

     this.qsoForm.markAsDirty();
   }
}
