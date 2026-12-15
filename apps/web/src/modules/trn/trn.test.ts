import { describe, expect, it } from 'vitest';
import { ApiError } from '@epms/api-client';
import { blankQuestion, markCorrect, moveItem, quizErrors, retype, toSaveRequest } from './lib';
import type { BuilderQuestion } from './types';

const tf = { trueEn: 'True', falseEn: 'False', trueAr: 'صح', falseAr: 'خطأ' };
const labels = { ...tf, optionEn: (n: number) => `Option ${n}` };
const multi = (): BuilderQuestion => ({
  ...blankQuestion('multi', labels),
  options: [
    { id: 'a', textEn: 'A', textAr: null, isCorrect: false },
    { id: 'b', textEn: 'B', textAr: null, isCorrect: true },
    { id: 'c', textEn: 'C', textAr: null, isCorrect: true },
  ],
});

describe('quiz builder helpers', () => {
  it('a blank question has the options its type needs', () => {
    expect(blankQuestion('single', labels).options.map((o) => o.isCorrect)).toEqual([true, false, false]);
    const t = blankQuestion('tf', labels);
    expect(t.options.map((o) => [o.textEn, o.textAr])).toEqual([['True', 'صح'], ['False', 'خطأ']]);
  });

  it('single choice keeps exactly one correct option; multiple choice toggles', () => {
    const m = multi();
    expect(markCorrect(m, 0).options.map((o) => o.isCorrect)).toEqual([true, true, true]);
    expect(markCorrect(m, 1).options.map((o) => o.isCorrect)).toEqual([false, false, true]);
    const s = retype(m, 'single', tf);
    expect(s.options.map((o) => o.isCorrect)).toEqual([false, true, false]);
    expect(markCorrect(s, 2).options.map((o) => o.isCorrect)).toEqual([false, false, true]);
  });

  it('turning a question into true/false gives two options and keeps the answer when it was the second one', () => {
    const q = { ...multi(), options: [{ id: 'x', textEn: 'X', textAr: null, isCorrect: false }, { id: 'y', textEn: 'Y', textAr: null, isCorrect: true }] };
    const t = retype(q, 'tf', tf);
    expect(t.options).toHaveLength(2);
    expect(t.options.map((o) => o.isCorrect)).toEqual([false, true]);
    expect(retype(t, 'tf', tf)).toBe(t);
  });

  it('the save body drops the draw count without a bank and keeps option ids', () => {
    const body = toSaveRequest({ passMark: 80, attemptsAllowed: null, randomize: true, drawFromBank: false, drawCount: 4 }, [multi()], 3);
    expect(body.settings.drawCount).toBeNull();
    expect(body.version).toBe(3);
    expect(body.questions[0]!.options.map((o) => o.id)).toEqual(['a', 'b', 'c']);
    expect(body.questions[0]).not.toHaveProperty('pending');
  });

  it('reads the 422 field errors by question index', () => {
    const err = new ApiError(422, { code: 'quiz_invalid', errors: { settings: ['pass_mark_invalid'], 'questions[2]': ['text_required'], other: ['x'] } });
    expect(quizErrors(err)).toEqual({ settings: ['pass_mark_invalid'], byIndex: { 2: ['text_required'] } });
    expect(quizErrors(new ApiError(409, { code: 'quiz_locked' }))).toBeNull();
    expect(quizErrors(new Error('x'))).toBeNull();
  });
});

describe('question order (G-M11-2)', () => {
  it('moves a question up or down and the saved order follows the list', () => {
    expect(moveItem(['a', 'b', 'c'], 2, 1)).toEqual(['a', 'c', 'b']);
    expect(moveItem(['a', 'b', 'c'], 0, 1)).toEqual(['b', 'a', 'c']);
  });
  it('ignores moves past either end', () => {
    expect(moveItem(['a', 'b'], 0, -1)).toEqual(['a', 'b']);
    expect(moveItem(['a', 'b'], 1, 2)).toEqual(['a', 'b']);
  });
});
