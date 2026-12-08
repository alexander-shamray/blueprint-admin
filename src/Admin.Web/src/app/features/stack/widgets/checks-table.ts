import { Component, input } from '@angular/core';
import { DoctorCheck } from '../../../core/host/host-types';

/** The host's checks as a table: what was checked, its verdict in words, and what the reads behind it said. */
@Component({
  selector: 'app-checks-table',
  template: `
    <table class="checks" [class]="kind()">
      <thead>
        <tr
          ><th scope="col">{{ checked() }}</th
          ><th scope="col" i18n>Verdict</th><th scope="col">{{ said() }}</th></tr
        >
      </thead>
      <tbody>
        @for (c of checks(); track c.name) {
          <tr [class]="'state-' + c.state">
            <th class="name" scope="row">{{ c.name }}</th>
            <td class="state">
              @switch (c.state) {
                @case ('Ok') {
                  <ng-container i18n>ok</ng-container>
                }
                @case ('Problem') {
                  <ng-container i18n>problem</ng-container>
                }
                @default {
                  <ng-container i18n>could not tell</ng-container>
                }
              }
            </td>
            <td class="detail">{{ c.detail }}</td>
          </tr>
        }
      </tbody>
    </table>
  `,
  styleUrl: './stack-widgets.css',
  // Angular strips whitespace-only text nodes between adjacent <td>s by default, which runs the cells' text
  // together; the specs assert on whitespace-collapsed row text.
  preserveWhitespaces: true,
})
export class ChecksTable {
  readonly checks = input.required<readonly DoctorCheck[]>();
  /** The table's own class beside `checks`, which tells two of them on one page apart. */
  readonly kind = input.required<'doctor' | 'device-reads'>();
  /** The first column's heading. */
  readonly checked = input.required<string>();
  /** The last column's heading. */
  readonly said = input.required<string>();
}
