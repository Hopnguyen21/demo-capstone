import React from 'react';
import { useAuth } from '../../app/providers/AuthContext';
import { ZoneAlertCenter } from '../../components/alerts/ZoneAlertCenter';

export const AlertsPage: React.FC = () => {
  const { role } = useAuth();
  return (
    <ZoneAlertCenter
      scopeLevel={role === 'FARMER' ? 'FARMER' : 'GLOBAL'}
      canManageRules={role === 'FARM_OWNER'}
    />
  );
};
