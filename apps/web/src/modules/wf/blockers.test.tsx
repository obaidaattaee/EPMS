import { renderHook } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { useBlockerLabel } from './actions';

describe('useBlockerLabel (FS-M08-3)', () => {
  it('names a missing custom field by its label, falling back to the key', () => {
    const fields = [{ key: 'regulatory_reference', labelEn: 'Regulatory reference', labelAr: 'المرجع التنظيمي' }];
    const { result } = renderHook(() => useBlockerLabel(undefined, fields));
    expect(result.current('metadata:regulatory_reference')).toContain('Regulatory reference');
    expect(result.current('metadata:regulatory_reference')).not.toContain('regulatory_reference');
    expect(result.current('metadata:risk_rating')).toContain('risk_rating');
  });
});
