import { Component, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { TraceLoad } from './trace-load';

/** The id, window and Reload a `TraceLoad` widget is driven with; the widget projects its own submit button. */
@Component({
  selector: 'app-trace-form',
  imports: [FormsModule],
  templateUrl: './trace-form.html',
  styleUrl: './trace-form.css',
})
export class TraceForm {
  readonly load = input.required<TraceLoad>();
}
